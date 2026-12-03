const API_PORTS = Array.from({ length: 11 }, (_, i) => 18522 + i);
let connection = null;
let currentTab = null;
let captureController = null;
let savedPage = null;
let tags = [];

const statusEl = document.getElementById('status');
const titleInput = document.getElementById('title');
const folderSelect = document.getElementById('folder');
const tagsInput = document.getElementById('tags-input');
const tagsContainer = document.getElementById('tags-container');
const descriptionInput = document.getElementById('description');
const inlineResources = document.getElementById('inline-css');
const saveBtn = document.getElementById('save-btn');
const reconnectBtn = document.getElementById('reconnect-btn');
const cancelBtn = document.getElementById('cancel-btn');
const openBtn = document.getElementById('open-btn');
const modeIndicator = document.getElementById('mode-indicator');
const modeText = document.getElementById('mode-text');
const vaultBadge = document.getElementById('vault-badge');

document.addEventListener('DOMContentLoaded', async () => {
    tagsInput.addEventListener('keydown', onTagInputKeydown);
    saveBtn.addEventListener('click', onSave);
    reconnectBtn.addEventListener('click', discover);
    cancelBtn.addEventListener('click', () => captureController?.abort());
    openBtn.addEventListener('click', onOpenSaved);

    try {
        const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
        currentTab = tab;
        titleInput.value = tab?.title || '';
        await discover();
    } catch (error) {
        setStatus('error', '无法读取当前标签页：' + error.message);
    }
});

async function discover() {
    connection = null;
    savedPage = null;
    saveBtn.disabled = true;
    saveBtn.hidden = false;
    openBtn.hidden = true;
    reconnectBtn.hidden = true;
    vaultBadge.hidden = true;
    folderSelect.disabled = true;
    folderSelect.replaceChildren(new Option('收藏库根目录', ''));
    setStatus('saving', '正在连接 WebForge 桌面应用…');

    for (const port of API_PORTS) {
        let desktop;
        try {
            const response = await fetch('http://localhost:' + port + '/api/ping', {
                cache: 'no-store',
                signal: AbortSignal.timeout(1500),
            });
            if (!response.ok) continue;
            desktop = await response.json();
            if (!desktop.token) continue;
        } catch {
            continue;
        }

        setConnected(true);
        if (!desktop.vaultOpen) {
            setStatus('warning', '桌面应用已连接。请先打开收藏库，再刷新保存位置。');
            reconnectBtn.hidden = false;
            return;
        }
        if (!desktop.vaultId) {
            setStatus('warning', '请更新 WebForge 桌面应用，以便确认收藏库和保存位置。');
            reconnectBtn.hidden = false;
            return;
        }

        const candidate = { port, token: desktop.token, vaultId: desktop.vaultId };
        vaultBadge.textContent = desktop.vaultName;
        vaultBadge.hidden = false;
        if (!await loadVaultFolders(candidate)) {
            setStatus('warning', '无法确认保存位置，请刷新后重试。');
            reconnectBtn.hidden = false;
            return;
        }
        connection = candidate;
        folderSelect.disabled = false;
        if (!/^(https?:|file:)/i.test(currentTab?.url || '')) {
            setStatus('warning', '这个标签页无法收藏。请切换到普通网页后再试。');
            return;
        }
        setStatus('connected', '请选择保存位置，或直接收藏到根目录。');
        saveBtn.disabled = false;
        return;
    }

    setStatus('error', '未检测到 WebForge。请启动桌面应用并打开收藏库。');
    setConnected(false);
    reconnectBtn.hidden = false;
}

async function loadVaultFolders(candidate) {
    try {
        const response = await send(candidate, '/api/folders?vaultId=' + encodeURIComponent(candidate.vaultId), {
            signal: AbortSignal.timeout(3000),
        });
        if (!response.ok) return false;
        const data = await response.json();
        if (!data.success || data.vaultId !== candidate.vaultId || !Array.isArray(data.folders)) return false;
        for (const folder of data.folders) folderSelect.add(new Option(folder, folder));
        return true;
    } catch {
        return false;
    }
}

function send(candidate, path, { body, signal } = {}) {
    const headers = { 'X-WebForge-Token': candidate.token };
    if (body) headers['Content-Type'] = 'application/json';
    return fetch('http://localhost:' + candidate.port + path, {
        method: body ? 'POST' : 'GET',
        headers,
        cache: 'no-store',
        body: body ? JSON.stringify(body) : undefined,
        signal,
    });
}

function setStatus(type, message) {
    statusEl.className = 'status ' + type;
    statusEl.textContent = message;
}

function setConnected(connected) {
    modeIndicator.className = connected ? 'mode-indicator' : 'mode-indicator offline';
    modeText.textContent = connected ? '桌面端已连接' : '未连接';
}

function onTagInputKeydown(event) {
    if (event.isComposing) return;
    if (event.key === 'Enter' || event.key === ',' || event.key === '，') {
        event.preventDefault();
        const value = tagsInput.value.trim();
        if (value && !tags.includes(value)) {
            tags.push(value);
            renderTags();
        }
        tagsInput.value = '';
    }
    if (event.key === 'Backspace' && tagsInput.value === '' && tags.length > 0) {
        tags.pop();
        renderTags();
    }
}

function renderTags() {
    tagsContainer.replaceChildren();
    for (const tag of tags) {
        const chip = document.createElement('span');
        chip.className = 'tag-chip';
        chip.textContent = '#' + tag + ' ';
        const remove = document.createElement('button');
        remove.type = 'button';
        remove.setAttribute('aria-label', '移除标签 ' + tag);
        remove.textContent = '×';
        remove.addEventListener('click', () => {
            tags = tags.filter(item => item !== tag);
            renderTags();
        });
        chip.append(remove);
        tagsContainer.append(chip);
    }
}

async function onSave() {
    if (!connection || !currentTab || captureController) return;

    const candidate = connection;
    const controller = new AbortController();
    captureController = controller;
    saveBtn.disabled = true;
    folderSelect.disabled = true;
    cancelBtn.hidden = false;
    setStatus('saving', '正在提取当前页面内容…');
    let refreshRequired = false;

    try {
        const shouldInline = inlineResources.checked;
        const [extracted] = await chrome.scripting.executeScript({
            target: { tabId: currentTab.id },
            func: extractPageHtml,
            args: [shouldInline],
        });
        controller.signal.throwIfAborted();

        const pendingTag = tagsInput.value.trim();
        const savedTags = pendingTag && !tags.includes(pendingTag) ? [...tags, pendingTag] : tags;
        setStatus('saving', shouldInline ? '正在保存并打包资源…' : '正在保存网页…');
        const response = await send(candidate, '/api/save-page', {
            body: {
                title: titleInput.value.trim() || currentTab.title || '未命名',
                html: extracted?.result || '',
                tags: savedTags,
                sourceUrl: currentTab.url,
                description: descriptionInput.value.trim(),
                folder: folderSelect.value,
                vaultId: candidate.vaultId,
                inlineResources: shouldInline,
            },
            signal: controller.signal,
        });
        const result = await response.json();
        if (response.ok && result.success) {
            savedPage = { path: result.path, vaultId: result.vaultId };
            openBtn.hidden = false;
            saveBtn.hidden = true;
            const report = result.capture;
            const details = [result.warning];
            const missing = (report?.missingStylesheets || 0) + (report?.missingImages || 0);
            if (missing) details.push(missing + ' 项资源未能打包。');
            if (report?.remainingRemoteReferences) details.push(report.remainingRemoteReferences + ' 项资源仍依赖网络。');
            const detail = details.filter(Boolean).join(' ');
            setStatus(detail ? 'warning' : 'connected', '已保存到 ' + result.path + (detail ? '。' + detail : ''));
        } else {
            refreshRequired = [400, 401, 409].includes(response.status);
            reconnectBtn.hidden = !refreshRequired;
            setStatus('error', '保存失败：' + (result.error || '未知错误'));
        }
    } catch (error) {
        if (controller.signal.aborted) {
            setStatus('warning', '已取消等待。若页面刚完成保存，可在收藏库中查看。');
        } else {
            setStatus('error', '保存失败：' + error.message);
            reconnectBtn.hidden = false;
        }
    } finally {
        captureController = null;
        cancelBtn.hidden = true;
        saveBtn.disabled = refreshRequired || !!savedPage;
        folderSelect.disabled = refreshRequired || !!savedPage;
    }
}

async function onOpenSaved() {
    if (!connection || !savedPage) return;
    openBtn.disabled = true;
    try {
        const response = await send(connection, '/api/open-file', {
            body: savedPage,
            signal: AbortSignal.timeout(4000),
        });
        const result = await response.json();
        if (!response.ok || !result.received) throw new Error(result.error || '桌面应用没有打开此页面');
        window.close();
    } catch (error) {
        setStatus('error', error.message);
    } finally {
        openBtn.disabled = false;
    }
}

function extractPageHtml(shouldInline) {
    const clone = document.documentElement.cloneNode(true);
    if (shouldInline) {
        let embeddedBytes = 0;
        clone.querySelectorAll('img').forEach((image, index) => {
            const original = document.images[index];
            const src = original?.currentSrc || original?.src;
            if (!src || src.startsWith('data:')) return;
            image.setAttribute('data-webforge-capture-src', src);
            if (!original.naturalWidth || !original.naturalHeight || embeddedBytes > 10_000_000 ||
                original.naturalWidth * original.naturalHeight > 4_000_000) return;
            try {
                const canvas = document.createElement('canvas');
                canvas.width = original.naturalWidth;
                canvas.height = original.naturalHeight;
                canvas.getContext('2d').drawImage(original, 0, 0);
                const data = canvas.toDataURL('image/png');
                if (data.length > 4_000_000) return;
                embeddedBytes += data.length;
                image.setAttribute('src', data);
                image.removeAttribute('data-webforge-capture-src');
                image.removeAttribute('data-src');
                image.removeAttribute('srcset');
                if (image.parentElement?.tagName === 'PICTURE')
                    image.parentElement.querySelectorAll('source').forEach(source => source.removeAttribute('srcset'));
            } catch {
                // The desktop will fetch images that the page cannot export from canvas.
            }
        });
    }
    clone.querySelectorAll('script, noscript').forEach(node => node.remove());
    return '<!DOCTYPE html>\n' + clone.outerHTML;
}
