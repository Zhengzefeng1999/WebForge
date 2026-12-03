// ═══════════════════════════════════════
// WebForge Collector — Background Service Worker
// ═══════════════════════════════════════

// 监听扩展安装/更新
chrome.runtime.onInstalled.addListener((details) => {
    if (details.reason === 'install') {
        console.log('[WebForge] Collector 已安装');
        // 可以在这里打开欢迎页面或设置说明
    } else if (details.reason === 'update') {
        console.log('[WebForge] Collector 已更新到', chrome.runtime.getManifest().version);
    }
});

// 监听来自 popup 的消息（虽然当前 popup 直接通过 fetch 通信，
// 但保留此通道用于未来的批量保存、右键菜单等功能）
chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
    if (message.type === 'save-page') {
        handleSavePage(message.data)
            .then(result => sendResponse(result))
            .catch(err => sendResponse({ success: false, error: err.message }));
        return true; // 保持消息通道开启（异步响应）
    }

    if (message.type === 'check-status') {
        checkDesktopStatus()
            .then(status => sendResponse(status))
            .catch(() => sendResponse({ connected: false }));
        return true;
    }
});

// ═══════ 核心功能 ═══════

async function handleSavePage(data) {
    const { title, html, tags, sourceUrl, description, folder, vaultId, inlineResources, port, token } = data;
    const apiPort = port || 18522;
    if (!token) return { success: false, error: '缺少 API 令牌，请先连接桌面应用' };

    try {
        const response = await fetch(`http://localhost:${apiPort}/api/save-page`, {
            method: 'POST',
            headers: {
                'Content-Type': 'application/json',
                'X-WebForge-Token': token,
            },
            body: JSON.stringify({ title, html, tags, sourceUrl, description, folder, vaultId, inlineResources }),
        });

        if (!response.ok) {
            const error = await response.text();
            throw new Error(error || `HTTP ${response.status}`);
        }

        return await response.json();
    } catch (err) {
        return { success: false, error: err.message };
    }
}

async function checkDesktopStatus(port = 18522) {
    // 桌面端端口被占用时会自动递增，探测一段范围
    for (let p = port; p < port + 11; p++) {
        try {
            const response = await fetch(`http://localhost:${p}/api/ping`, {
                method: 'GET',
                cache: 'no-store',
                signal: AbortSignal.timeout(1500),
            });
            if (response.ok) {
                const data = await response.json();
                if (!data.token) continue;
                return { connected: true, port: data.port || p, token: data.token, vaultId: data.vaultId, vaultOpen: data.vaultOpen };
            }
        } catch { /* 继续尝试下一个端口 */ }
    }
    return { connected: false };
}

// ═══════ 未来功能预留 ═══════

// 右键菜单：保存选中文本为 HTML 笔记
// chrome.contextMenus.create({
//     id: 'webforge-save-selection',
//     title: '保存选中内容到 WebForge',
//     contexts: ['selection'],
// });

// 快捷键：Ctrl+Shift+W → 快速保存当前页面
// chrome.commands.onCommand.addListener((command) => {
//     if (command === 'quick-save') { ... }
// });
