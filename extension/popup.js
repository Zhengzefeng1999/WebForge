// ═══════════════════════════════════════
// WebForge Collector — Popup Script
// ═══════════════════════════════════════

const API_BASE_PORTS = Array.from({ length: 11 }, (_, i) => 18522 + i); // 与桌面端端口自动递增策略匹配
let apiPort = null;
let apiToken = null;
let currentTab = null;

// DOM 元素
const statusEl = document.getElementById('status');
const titleInput = document.getElementById('title');
const tagsInput = document.getElementById('tags-input');
const tagsContainer = document.getElementById('tags-container');
const descriptionInput = document.getElementById('description');
const inlineCssToggle = document.getElementById('inline-css');
const saveBtn = document.getElementById('save-btn');
const modeIndicator = document.getElementById('mode-indicator');
const modeText = document.getElementById('mode-text');

// 标签状态
let tags = [];

// ═══════ 初始化 ═══════

document.addEventListener('DOMContentLoaded', async () => {
    // 获取当前标签页
    const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
    currentTab = tab;

    // 预填标题
    titleInput.value = tab.title || '';

    // 尝试连接桌面应用
    await discoverApiPort();

    // 事件绑定
    tagsInput.addEventListener('keydown', onTagInputKeydown);
    saveBtn.addEventListener('click', onSave);
});

// ═══════ API 发现 ═══════

async function discoverApiPort() {
    setStatus('saving', '🔍 正在连接 WebForge 桌面应用...');

    for (const port of API_BASE_PORTS) {
        try {
            const res = await fetch(`http://localhost:${port}/api/ping`, {
                method: 'GET',
                cache: 'no-store',
                signal: AbortSignal.timeout(2000),
            });
            if (res.ok) {
                const data = await res.json();
                // 桌面端每次启动都会生成新令牌，旧的必须丢弃
                if (!data.token) continue;
                apiPort = port;
                apiToken = data.token;
                setStatus('connected', `✅ 已连接 WebForge (端口 ${port})`);
                updateModeIndicator(true);
                return;
            }
        } catch {
            // 端口不可用，继续尝试
        }
    }

    setStatus('error', '❌ 未检测到 WebForge 桌面应用。请先启动 WebForge 并打开 Vault。');
    updateModeIndicator(false);
    saveBtn.disabled = true;
}

function setStatus(type, message) {
    statusEl.className = `status ${type}`;
    statusEl.textContent = message;
}

function updateModeIndicator(connected) {
    if (connected) {
        modeIndicator.className = 'mode-indicator';
        modeText.textContent = '已连接';
    } else {
        modeIndicator.className = 'mode-indicator offline';
        modeText.textContent = '未连接';
    }
}

// ═══════ 标签管理 ═══════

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
    // Backspace 删除最后一个标签
    if (e.key === 'Backspace' && tagsInput.value === '' && tags.length > 0) {
        tags.pop();
        renderTags();
    }
}

function removeTag(tag) {
    tags = tags.filter(t => t !== tag);
    renderTags();
}

function renderTags() {
    tagsContainer.innerHTML = tags.map(tag =>
        `<span class="tag-chip" data-tag="${escapeHtml(tag)}">
            ${escapeHtml(tag)}
            <span class="remove" data-remove="${escapeHtml(tag)}">×</span>
        </span>`
    ).join('');

    // 绑定点击事件
    tagsContainer.querySelectorAll('.tag-chip').forEach(chip => {
        chip.addEventListener('click', (e) => {
            const removeSpan = e.target.closest('[data-remove]');
            if (removeSpan) {
                removeTag(removeSpan.dataset.remove);
            }
        });
    });
}

// ═══════ 保存 ═══════

async function onSave() {
    if (!apiPort || !apiToken) {
        setStatus('error', '未连接到 WebForge');
        return;
    }

    if (!currentTab) {
        setStatus('error', '无法获取当前页面信息');
        return;
    }

    setStatus('saving', '⏳ 正在提取页面内容...');
    saveBtn.disabled = true;

    try {
        // 从内容脚本提取页面 HTML
        const shouldInline = inlineCssToggle.checked;

        const [extractResult] = await chrome.scripting.executeScript({
            target: { tabId: currentTab.id },
            func: extractPageHtml,
            args: [shouldInline],
        });

        const html = extractResult?.result || '';
        const title = titleInput.value.trim() || currentTab.title || '未命名';
        const description = descriptionInput.value.trim();

        setStatus('saving', '📤 正在发送到 WebForge...');

        const response = await fetch(`http://localhost:${apiPort}/api/save-page`, {
            method: 'POST',
            headers: {
                'Content-Type': 'application/json',
                'X-WebForge-Token': apiToken,   // 桌面端本次会话的 API 令牌
            },
            body: JSON.stringify({
                title,
                html,
                tags,
                sourceUrl: currentTab.url,
                description,
            }),
        });

        const result = await response.json();

        if (result.success) {
            setStatus('connected', `✅ 已保存！(${result.path})`);
            // 3 秒后自动关闭弹窗
            setTimeout(() => window.close(), 2000);
        } else {
            setStatus('error', `❌ 保存失败: ${result.error || '未知错误'}`);
        }
    } catch (err) {
        setStatus('error', `❌ 出错: ${err.message}`);
    } finally {
        saveBtn.disabled = false;
    }
}

// ═══════ 页面内容提取（注入到页面中执行） ═══════

// 注意：必须是 async 函数，内部有 await 的 canvas 图片转换，
// chrome.scripting.executeScript 会等待返回的 Promise。
async function extractPageHtml(shouldInline) {
    const clone = document.documentElement.cloneNode(true);

    // 移除所有 <script> 标签（安全 + 减少体积）
    clone.querySelectorAll('script').forEach(s => s.remove());

    // 移除所有 <noscript> 标签
    clone.querySelectorAll('noscript').forEach(n => n.remove());

    // 如果启用内联，将外部资源转为内联
    if (shouldInline) {
        // 内联外部 CSS
        clone.querySelectorAll('link[rel="stylesheet"]').forEach(link => {
            const href = link.getAttribute('href');
            if (href) {
                try {
                    // 注意：这里无法发起跨域 fetch（内容脚本的限制）
                    // 所以只能标记，实际内联由桌面应用的 ScraperService 完成
                    link.setAttribute('data-webforge-inline', href);
                } catch (_) { }
            }
        });

        // 将图片转为 data URI（通过 canvas）——异步转换必须 await，
        // 否则 outerHTML 会在转换完成前返回，"内联图片"永远不生效
        const imgs = Array.from(clone.querySelectorAll('img[src]'));
        await Promise.all(imgs.map(async img => {
            const src = img.getAttribute('src');
            if (!src || src.startsWith('data:')) return;

            try {
                // 利用 canvas 转换已加载的图片
                const canvas = document.createElement('canvas');
                canvas.width = img.naturalWidth || img.width;
                canvas.height = img.naturalHeight || img.height;
                if (canvas.width === 0 || canvas.height === 0) return;

                const ctx = canvas.getContext('2d');
                ctx.drawImage(img, 0, 0);
                const dataUri = canvas.toDataURL('image/png');
                img.setAttribute('src', dataUri);
                img.setAttribute('data-webforge-original-src', src);
            } catch (_) { }
        }));
    }

    // 添加保存来源标记
    const comment = document.createComment(
        ` Saved by WebForge from ${window.location.href} on ${new Date().toISOString()} `);
    clone.insertBefore(comment, clone.firstChild);

    return '<!DOCTYPE html>\n' + clone.outerHTML;
}

// ═══════ 辅助 ═══════

function escapeHtml(str) {
    const div = document.createElement('div');
    div.textContent = str;
    return div.innerHTML;
}
