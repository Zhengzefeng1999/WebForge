// ═══════════════════════════════════════
// WebForge Collector v0.2 — Popup Script
// ═══════════════════════════════════════

const API_BASE_PORTS = Array.from({ length: 11 }, (_, i) => 18522 + i);
let apiPort = null;
let apiToken = null;
let currentTab = null;

const statusEl = document.getElementById('status');
const titleInput = document.getElementById('title');
const folderSelect = document.getElementById('folder');
const tagsInput = document.getElementById('tags-input');
const tagsContainer = document.getElementById('tags-container');
const descriptionInput = document.getElementById('description');
const inlineCssToggle = document.getElementById('inline-css');
const saveBtn = document.getElementById('save-btn');
const modeIndicator = document.getElementById('mode-indicator');
const modeText = document.getElementById('mode-text');
const vaultBadge = document.getElementById('vault-badge');

let tags = [];

document.addEventListener('DOMContentLoaded', async () => {
    const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
    currentTab = tab;
    titleInput.value = tab?.title || '';

    await discoverApiPort();

    tagsInput.addEventListener('keydown', onTagInputKeydown);
    saveBtn.addEventListener('click', onSave);
});

async function discoverApiPort() {
    setStatus('saving', '正在连接 WebForge 桌面应用…');

    for (const port of API_BASE_PORTS) {
        try {
            const res = await fetch(`http://localhost:${port}/api/ping`, {
                method: 'GET',
                cache: 'no-store',
                signal: AbortSignal.timeout(1500),
            });
            if (res.ok) {
                const data = await res.json();
                if (!data.token) continue;
                apiPort = port;
                apiToken = data.token;
                setStatus('connected', `已连接 WebForge (端口 ${port})`);
                updateModeIndicator(true);
                if (data.vaultName) {
                    vaultBadge.textContent = data.vaultName;
                    vaultBadge.style.display = 'inline-block';
                }
                await loadVaultFolders();
                return;
            }
        } catch {
            // try next port
        }
    }

    setStatus('error', '未检测到 WebForge 桌面应用，请先启动 WebForge 并打开 Vault。');
    updateModeIndicator(false);
    saveBtn.disabled = true;
}

async function loadVaultFolders() {
    if (!apiPort || !apiToken) return;
    try {
        const res = await fetch(`http://localhost:${apiPort}/api/folders`, {
            method: 'GET',
            headers: { 'X-WebForge-Token': apiToken },
            cache: 'no-store',
        });
        if (!res.ok) return;
        const data = await res.json();
        if (data.success && Array.isArray(data.folders)) {
            folderSelect.innerHTML = '<option value="">Vault 根目录</option>' +
                data.folders.map(f => `<option value="${escapeHtml(f)}">${escapeHtml(f)}</option>`).join('');
        }
    } catch {
        // older server fallback
    }
}

function setStatus(type, message) {
    statusEl.className = `status ${type}`;
    statusEl.textContent = message;
}

function updateModeIndicator(connected) {
    modeIndicator.className = connected ? 'mode-indicator' : 'mode-indicator offline';
    modeText.textContent = connected ? '已连接' : '未连接';
}

function onTagInputKeydown(e) {
    if (e.key === 'Enter' || e.key === ',') {
        e.preventDefault();
        const value = tagsInput.value.trim().replace(/,/g, '');
        if (value && !tags.includes(value)) {
            tags.push(value);
            renderTags();
        }
        tagsInput.value = '';
    }
    if (e.key === 'Backspace' && tagsInput.value === '' && tags.length > 0) {
        tags.pop();
        renderTags();
    }
}

function renderTags() {
    tagsContainer.innerHTML = tags.map(tag =>
        `<span class="tag-chip" data-tag="${escapeHtml(tag)}">#${escapeHtml(tag)} <span data-remove="${escapeHtml(tag)}">×</span></span>`
    ).join('');

    tagsContainer.querySelectorAll('[data-remove]').forEach(el => {
        el.addEventListener('click', (e) => {
            e.stopPropagation();
            const t = el.dataset.remove;
            tags = tags.filter(x => x !== t);
            renderTags();
        });
    });
}

async function onSave() {
    if (!apiPort || !apiToken || !currentTab) {
        setStatus('error', '未连接到 WebForge');
        return;
    }

    setStatus('saving', '正在提取当前页面内容…');
    saveBtn.disabled = true;

    try {
        const shouldInline = inlineCssToggle.checked;
        const [extractResult] = await chrome.scripting.executeScript({
            target: { tabId: currentTab.id },
            func: extractPageHtml,
            args: [shouldInline],
        });

        const html = extractResult?.result || '';
        const title = titleInput.value.trim() || currentTab.title || '未命名';
        const description = descriptionInput.value.trim();
        const folder = folderSelect.value || '';

        setStatus('saving', '正在发送并内联资源…');

        const response = await fetch(`http://localhost:${apiPort}/api/save-page`, {
            method: 'POST',
            headers: {
                'Content-Type': 'application/json',
                'X-WebForge-Token': apiToken,
            },
            body: JSON.stringify({
                title,
                html,
                tags,
                sourceUrl: currentTab.url,
                description,
                folder,
            }),
        });

        const result = await response.json();
        if (result.success) {
            setStatus('connected', `已保存到 ${result.path}`);
            setTimeout(() => window.close(), 1800);
        } else {
            setStatus('error', `保存失败：${result.error || '未知错误'}`);
        }
    } catch (err) {
        setStatus('error', `出错：${err.message}`);
    } finally {
        saveBtn.disabled = false;
    }
}

async function extractPageHtml(shouldInline) {
    const clone = document.documentElement.cloneNode(true);
    clone.querySelectorAll('script').forEach(s => s.remove());
    clone.querySelectorAll('noscript').forEach(n => n.remove());

    if (shouldInline) {
        clone.querySelectorAll('link[rel="stylesheet"]').forEach(link => {
            const href = link.getAttribute('href');
            if (href) {
                try { link.setAttribute('data-webforge-inline', href); } catch (_) { }
            }
        });

        const imgs = Array.from(clone.querySelectorAll('img[src]'));
        await Promise.all(imgs.map(async img => {
            const src = img.getAttribute('src');
            if (!src || src.startsWith('data:')) return;
            try {
                const canvas = document.createElement('canvas');
                canvas.width = img.naturalWidth || img.width;
                canvas.height = img.naturalHeight || img.height;
                if (canvas.width === 0 || canvas.height === 0) return;
                const ctx = canvas.getContext('2d');
                ctx.drawImage(img, 0, 0);
                img.setAttribute('src', canvas.toDataURL('image/png'));
                img.setAttribute('data-webforge-original-src', src);
            } catch (_) { }
        }));
    }

    const comment = document.createComment(
        ` Saved by WebForge from ${window.location.href} on ${new Date().toISOString()} `
    );
    clone.insertBefore(comment, clone.firstChild);
    return '<!DOCTYPE html>\n' + clone.outerHTML;
}

function escapeHtml(str) {
    const div = document.createElement('div');
    div.textContent = str;
    return div.innerHTML;
}
