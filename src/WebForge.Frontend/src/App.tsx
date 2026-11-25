import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  Code2,
  Columns2,
  ExternalLink,
  Eye,
  FileCode2,
  Info,
  Save,
  WrapText,
  X,
  Radio,
} from 'lucide-react';
import { api, getBootConfig, postNative } from './api';
import { applyThemeToDocument, getThemeById } from './themes';
import type {
  AppSettings,
  GitOverview,
  HtmlDocumentMeta,
  OpenTab,
  ToastItem,
  VaultSnapshot,
  VaultTreeNode,
} from './types';
import { TitleBar } from './components/TitleBar';
import { Sidebar, type SidebarTab } from './components/Sidebar';
import { MonacoCodeEditor } from './components/MonacoCodeEditor';
import { PreviewPane } from './components/PreviewPane';
import { TerminalDrawer } from './components/TerminalDrawer';
import { MetadataDrawer } from './components/MetadataDrawer';
import { GitModal } from './components/GitModal';
import { WelcomeView } from './components/WelcomeView';
import {
  CommandPalette,
  ConfirmModal,
  NewFileModal,
  NewFolderModal,
  ScrapeModal,
  ToastStack,
  type ConfirmDialogState,
  type PaletteCommand,
} from './components/Overlays';

const EMPTY_VAULT: VaultSnapshot = {
  isOpen: false,
  vaultPath: '',
  vaultName: '',
  fileCount: 0,
  tree: [],
  files: [],
  tags: [],
  folders: [],
  templates: [],
  recentFiles: [],
  autoCommit: true,
  autoCommitDelaySeconds: 5,
  autoPullOnStartup: true,
};

const DEFAULT_SETTINGS: AppSettings = {
  recentVaults: [],
  themeIndex: 0,
  themeId: 'aurora-dark',
  viewMode: 'preview',
  windowWidth: 1440,
  windowHeight: 920,
  windowMaximized: false,
  sidebarWidth: 264,
  sidebarCollapsed: false,
  terminalHeight: 240,
  terminalShell: 'powershell',
  editorFontSize: 14,
  editorWordWrap: true,
  editorMinimap: true,
  previewViewport: 'desktop',
};

export const App: React.FC = () => {
  const [booting, setBooting] = useState(true);
  const [bootError, setBootError] = useState<string | null>(null);
  const [apiPort, setApiPort] = useState(getBootConfig().apiPort);
  const [settings, setSettings] = useState<AppSettings>(DEFAULT_SETTINGS);
  const [vault, setVault] = useState<VaultSnapshot>(EMPTY_VAULT);
  const [git, setGit] = useState<GitOverview | null>(null);
  const [isMaximized, setIsMaximized] = useState(getBootConfig().maximized);

  // 工作区核心状态
  const [openTabs, setOpenTabs] = useState<OpenTab[]>([]);
  const [activeTabPath, setActiveTabPath] = useState<string | null>(null);
  const [editorExternalVersion, setEditorExternalVersion] = useState(0);
  const [cursorPos, setCursorPos] = useState({ line: 1, column: 1 });
  const [splitRatio, setSplitRatio] = useState(0.5);
  const [isDraggingSplit, setIsDraggingSplit] = useState(false);

  // 侧边栏与抽屉状态
  const [sidebarTab, setSidebarTab] = useState<SidebarTab>('files');
  const [selectedNodePath, setSelectedNodePath] = useState<string | null>(null);
  const [selectedTag, setSelectedTag] = useState<string | null>(null);
  const [searchScope, setSearchScope] = useState<string | null>(null);
  const [renamingPath, setRenamingPath] = useState<string | null>(null);
  const [metaDrawerOpen, setMetaDrawerOpen] = useState(false);
  const [terminalOpen, setTerminalOpen] = useState(false);
  const [isSyncing, setIsSyncing] = useState(false);

  // 弹窗与提示
  const [paletteOpen, setPaletteOpen] = useState(false);
  const [newFileModal, setNewFileModal] = useState<{ open: boolean; folder: string }>({ open: false, folder: '' });
  const [newFolderModal, setNewFolderModal] = useState<{ open: boolean; parent: string }>({ open: false, parent: '' });
  const [scrapeModal, setScrapeModal] = useState<{ open: boolean; folder: string }>({ open: false, folder: '' });
  const [gitModal, setGitModal] = useState<{ open: boolean; tab: 'changes' | 'history' | 'config' }>({
    open: false,
    tab: 'changes',
  });
  const [confirmDialog, setConfirmDialog] = useState<ConfirmDialogState | null>(null);
  const [toasts, setToasts] = useState<ToastItem[]>([]);
  const [tabContextMenu, setTabContextMenu] = useState<{ x: number; y: number; path: string } | null>(null);

  const activeTheme = useMemo(() => getThemeById(settings.themeId), [settings.themeId]);
  const activeTab = useMemo(
    () => openTabs.find((t) => t.path === activeTabPath) ?? null,
    [openTabs, activeTabPath]
  );

  // Refs 给防抖/WebSocket/快捷键使用，避免闭包陈旧值
  const openTabsRef = useRef(openTabs);
  openTabsRef.current = openTabs;
  const activeTabPathRef = useRef(activeTabPath);
  activeTabPathRef.current = activeTabPath;
  const settingsRef = useRef(settings);
  settingsRef.current = settings;
  const vaultRef = useRef(vault);
  vaultRef.current = vault;
  const previewTimersRef = useRef<Map<string, number>>(new Map());
  const openSeqRef = useRef(0);
  const workspaceRef = useRef<HTMLDivElement>(null);

  // ═══════ Toast 通知 ═══════

  const notify = useCallback((kind: ToastItem['kind'], title: string, detail?: string) => {
    const id = `${Date.now()}_${Math.random().toString(36).slice(2, 7)}`;
    setToasts((prev) => [...prev.slice(-3), { id, kind, title, detail }]);
    const ttl = kind === 'error' ? 5200 : 3200;
    window.setTimeout(() => {
      setToasts((prev) => prev.filter((t) => t.id !== id));
    }, ttl);
  }, []);

  // ═══════ 主题应用 & 窗口标题 ═══════

  useEffect(() => {
    applyThemeToDocument(activeTheme);
  }, [activeTheme]);

  useEffect(() => {
    const title = activeTab
      ? `${activeTab.isDirty ? '● ' : ''}${activeTab.title} — WebForge`
      : vault.isOpen
      ? `${vault.vaultName} — WebForge`
      : 'WebForge';
    document.title = title;
    postNative({ type: 'window:title', title });
  }, [activeTab?.title, activeTab?.isDirty, vault.isOpen, vault.vaultName]);

  // ═══════ 设置持久化辅助 ═══════

  const updateSettings = useCallback((patch: Partial<AppSettings>) => {
    setSettings((prev) => ({ ...prev, ...patch }));
    api.patchSettings(patch).catch(() => {});
  }, []);

  // ═══════ 打开文件 / 保存 / 刷新 ═══════

  const openFile = useCallback(
    async (relativePath: string) => {
      const existing = openTabsRef.current.find((t) => t.path === relativePath);
      if (existing) {
        setActiveTabPath(existing.path);
        setSelectedNodePath(existing.path);
        return;
      }

      const seq = ++openSeqRef.current;
      try {
        const data = await api.readFile(relativePath);
        if (seq !== openSeqRef.current) return; // 快速连点时丢弃过期的读取，彻底消除竞态串页

        const newTab: OpenTab = {
          path: data.relativePath,
          fileName: data.fileName,
          title: data.meta.title || data.fileName.replace(/\.html?$/i, ''),
          content: data.html,
          savedContent: data.html,
          meta: data.meta,
          isDirty: false,
          sizeBytes: data.sizeBytes,
          lastModified: data.lastModified,
          previewRevision: Date.now(),
        };

        setOpenTabs((prev) => {
          if (prev.some((t) => t.path === newTab.path)) return prev;
          return [...prev, newTab];
        });
        setActiveTabPath(newTab.path);
        setSelectedNodePath(newTab.path);
      } catch (e) {
        notify('error', '打开文件失败', (e as Error).message);
      }
    },
    [notify]
  );

  const refreshVault = useCallback(async (reloadCleanTabs = false) => {
    if (!vaultRef.current.isOpen) return;
    try {
      const snap = await api.getTree();
      setVault(snap);
      api
        .gitOverview()
        .then(setGit)
        .catch(() => {});

      if (reloadCleanTabs) {
        const currentTabs = openTabsRef.current;
        for (const tab of currentTabs) {
          if (tab.isDirty) continue;
          try {
            const fresh = await api.readFile(tab.path);
            if (fresh.html !== tab.content) {
              setOpenTabs((prev) =>
                prev.map((t) =>
                  t.path === tab.path && !t.isDirty
                    ? {
                        ...t,
                        content: fresh.html,
                        savedContent: fresh.html,
                        meta: fresh.meta,
                        title: fresh.meta.title || t.title,
                        sizeBytes: fresh.sizeBytes,
                        lastModified: fresh.lastModified,
                        previewRevision: Date.now(),
                      }
                    : t
                )
              );
              setEditorExternalVersion((v) => v + 1);
            }
          } catch {
            // 文件可能在外部被删
          }
        }
      }
    } catch {
      // ignore
    }
  }, []);

  const saveTab = useCallback(
    async (tabPath?: string): Promise<boolean> => {
      const targetPath = tabPath ?? activeTabPathRef.current;
      if (!targetPath) return false;
      const tab = openTabsRef.current.find((t) => t.path === targetPath);
      if (!tab) return false;

      try {
        const res = await api.saveFile({ path: tab.path, html: tab.content });
        setOpenTabs((prev) =>
          prev.map((t) =>
            t.path === tab.path
              ? {
                  ...t,
                  savedContent: tab.content,
                  isDirty: false,
                  meta: res.meta ?? t.meta,
                  title: res.meta?.title || t.title,
                  sizeBytes: new Blob([tab.content]).size,
                  previewRevision: Date.now(),
                }
              : t
          )
        );
        notify('success', `已保存 ${tab.title}`);
        void refreshVault(false);
        return true;
      } catch (e) {
        notify('error', '保存失败', (e as Error).message);
        return false;
      }
    },
    [notify, refreshVault]
  );

  // ═══════ 脏标签保护（关闭标签 / 切换 Vault / 退出应用） ═══════

  const guardDirtyAction = useCallback(
    (tabsToCheck: OpenTab[], title: string, proceed: () => void | Promise<void>) => {
      const dirty = tabsToCheck.filter((t) => t.isDirty);
      if (dirty.length === 0) {
        void proceed();
        return;
      }
      setConfirmDialog({
        title,
        message: `有 ${dirty.length} 个页面包含未保存的修改：`,
        items: dirty.map((d) => d.title),
        primaryLabel: '保存并继续',
        secondaryLabel: '放弃修改',
        onPrimary: async () => {
          for (const d of dirty) {
            const ok = await saveTab(d.path);
            if (!ok) return;
          }
          await proceed();
        },
        onSecondary: async () => {
          await proceed();
        },
      });
    },
    [saveTab]
  );

  const forceCloseTab = useCallback((path: string) => {
    void api.clearPreviewBuffer(path).catch(() => {});
    setOpenTabs((prev) => {
      const idx = prev.findIndex((t) => t.path === path);
      if (idx < 0) return prev;
      const next = prev.filter((t) => t.path !== path);
      if (activeTabPathRef.current === path) {
        const fallback = next[Math.min(idx, next.length - 1)]?.path ?? null;
        setActiveTabPath(fallback);
      }
      return next;
    });
  }, []);

  const requestCloseTab = useCallback(
    (path: string) => {
      const tab = openTabsRef.current.find((t) => t.path === path);
      if (!tab) return;
      guardDirtyAction([tab], `关闭「${tab.title}」？`, () => forceCloseTab(path));
    },
    [guardDirtyAction, forceCloseTab]
  );

  // ═══════ 切换 Vault（含未保存保护，彻底解决切换 Vault 串写 bug） ═══════

  const applyOpenedVault = useCallback(
    (snap: VaultSnapshot, gitOv: GitOverview | null, updatedSettings?: AppSettings) => {
      setOpenTabs([]);
      setActiveTabPath(null);
      setSelectedNodePath(null);
      setSelectedTag(null);
      setSearchScope(null);
      setMetaDrawerOpen(false);
      setVault(snap);
      setGit(gitOv);
      if (updatedSettings) setSettings(updatedSettings);
      notify('info', `已打开 Vault：${snap.vaultName}`, `${snap.fileCount} 个页面`);
    },
    [notify]
  );

  const pickVault = useCallback(() => {
    guardDirtyAction(openTabsRef.current, '切换 Vault 前保存修改？', async () => {
      try {
        const res = await api.pickVault();
        if (!res.cancelled && res.vault) {
          applyOpenedVault(res.vault, res.git ?? null, res.settings);
        }
      } catch (e) {
        notify('error', '打开 Vault 失败', (e as Error).message);
      }
    });
  }, [guardDirtyAction, applyOpenedVault, notify]);

  const openVaultByPath = useCallback(
    (path: string) => {
      guardDirtyAction(openTabsRef.current, '切换 Vault 前保存修改？', async () => {
        try {
          const res = await api.openVault(path);
          applyOpenedVault(res.vault, res.git, res.settings);
        } catch (e) {
          notify('error', '打开 Vault 失败', (e as Error).message);
        }
      });
    },
    [guardDirtyAction, applyOpenedVault, notify]
  );

  // ═══════ 初始 Bootstrap + 事件 WebSocket ═══════

  useEffect(() => {
    let ws: WebSocket | null = null;
    let disposed = false;
    let reconnectTimer: number | undefined;

    const connectWs = () => {
      if (disposed) return;
      try {
        ws = new WebSocket(api.buildEventsWsUrl());
        ws.onmessage = (ev) => {
          try {
            const msg = JSON.parse(ev.data as string) as { type?: string; payload?: Record<string, unknown> };
            switch (msg.type) {
              case 'vault:changed':
                void refreshVault(true);
                break;
              case 'extension:page-saved': {
                const p = String(msg.payload?.path || '');
                const title = String(msg.payload?.title || p);
                notify('success', `浏览器扩展已保存：${title}`, p);
                void refreshVault(false);
                break;
              }
              case 'file:open-requested': {
                const p = String(msg.payload?.path || '');
                if (p) void openFile(p);
                break;
              }
              case 'files:imported': {
                const imported = (msg.payload?.imported as string[]) || [];
                if (imported.length > 0) {
                  notify('success', `已导入 ${imported.length} 个 HTML 文件`);
                  void refreshVault(false).then(() => openFile(imported[0]));
                }
                break;
              }
              case 'git:auto-committed':
                api.gitOverview().then(setGit).catch(() => {});
                break;
              case 'git:auto-pulled': {
                const ok = Boolean(msg.payload?.success);
                const text = String(msg.payload?.message || '');
                api.gitOverview().then(setGit).catch(() => {});
                if (ok && !text.includes('已是最新')) {
                  notify('info', `启动自动 Pull：${text}`);
                  void refreshVault(true);
                } else if (!ok) {
                  notify('warning', '启动自动 Pull 未完成', text);
                }
                break;
              }
              case 'window:state':
                setIsMaximized(Boolean(msg.payload?.maximized));
                break;
              case 'window:request-close': {
                const dirty = openTabsRef.current.filter((t) => t.isDirty);
                if (dirty.length === 0) {
                  postNative({ type: 'window:confirm-close' });
                } else {
                  guardDirtyAction(openTabsRef.current, '退出 WebForge 前保存修改？', () => {
                    postNative({ type: 'window:confirm-close' });
                  });
                }
                break;
              }
            }
          } catch {
            // ignore
          }
        };
        ws.onclose = () => {
          if (!disposed) {
            reconnectTimer = window.setTimeout(connectWs, 1500);
          }
        };
      } catch {
        if (!disposed) reconnectTimer = window.setTimeout(connectWs, 2000);
      }
    };

    api
      .bootstrap()
      .then((data) => {
        if (disposed) return;
        setApiPort(data.apiPort);
        setSettings(data.settings);
        setVault(data.vault);
        setGit(data.git);
        setBooting(false);
        connectWs();
      })
      .catch((err: Error) => {
        if (!disposed) {
          setBootError(err.message);
          setBooting(false);
        }
      });

    return () => {
      disposed = true;
      if (reconnectTimer) window.clearTimeout(reconnectTimer);
      try {
        ws?.close();
      } catch {
        // ignore
      }
    };
  }, [guardDirtyAction, notify, openFile, refreshVault]);

  // ═══════ 编辑器输入 → 220ms 防抖推送内存实时预览缓冲 ═══════

  const pushPreviewBuffer = useCallback((path: string, html: string) => {
    api
      .updatePreviewBuffer(path, html)
      .then((res) => {
        setOpenTabs((prev) =>
          prev.map((t) => (t.path === path ? { ...t, previewRevision: res.revision } : t))
        );
      })
      .catch(() => {});
  }, []);

  const handleEditorChange = useCallback(
    (path: string, newContent: string) => {
      setOpenTabs((prev) =>
        prev.map((t) =>
          t.path === path
            ? { ...t, content: newContent, isDirty: newContent !== t.savedContent }
            : t
        )
      );

      // 纯源码模式跳过预览推送，切回分屏/预览时自动补刷
      if (settingsRef.current.viewMode === 'source') return;

      const oldTimer = previewTimersRef.current.get(path);
      if (oldTimer) window.clearTimeout(oldTimer);
      const timer = window.setTimeout(() => {
        previewTimersRef.current.delete(path);
        pushPreviewBuffer(path, newContent);
      }, 220);
      previewTimersRef.current.set(path, timer);
    },
    [pushPreviewBuffer]
  );

  const setViewMode = useCallback(
    (mode: 'source' | 'split' | 'preview') => {
      const prev = settingsRef.current.viewMode;
      updateSettings({ viewMode: mode });
      if (prev === 'source' && mode !== 'source') {
        const cur = openTabsRef.current.find((t) => t.path === activeTabPathRef.current);
        if (cur && cur.isDirty) {
          pushPreviewBuffer(cur.path, cur.content);
        }
      }
    },
    [updateSettings, pushPreviewBuffer]
  );

  // ═══════ 文件 CRUD 动作 ═══════

  const handleCreateFile = async (payload: { folder: string; fileName: string; title: string; templateId: string }) => {
    try {
      const res = await api.createFile(payload);
      setVault(res.vault);
      notify('success', `已创建页面：${res.path}`);
      await openFile(res.path);
      if (settingsRef.current.viewMode === 'preview') {
        setViewMode('split');
      }
    } catch (e) {
      notify('error', '创建文件失败', (e as Error).message);
      throw e;
    }
  };

  const handleCreateFolder = async (fullRelPath: string) => {
    try {
      const res = await api.createFolder(fullRelPath);
      setVault(res.vault);
      notify('success', `已创建文件夹：${res.path}`);
    } catch (e) {
      notify('error', '创建文件夹失败', (e as Error).message);
    }
  };

  const syncMovedPaths = useCallback((fromPath: string, toPath: string) => {
    const prefix = `${fromPath}/`;
    setOpenTabs((prev) =>
      prev.map((t) => {
        if (t.path === fromPath) {
          return { ...t, path: toPath, fileName: toPath.split('/').pop() || t.fileName };
        }
        if (t.path.startsWith(prefix)) {
          const updated = `${toPath}/${t.path.slice(prefix.length)}`;
          return { ...t, path: updated, fileName: updated.split('/').pop() || t.fileName };
        }
        return t;
      })
    );
    setActiveTabPath((cur) => {
      if (!cur) return cur;
      if (cur === fromPath) return toPath;
      if (cur.startsWith(prefix)) return `${toPath}/${cur.slice(prefix.length)}`;
      return cur;
    });
    setSelectedNodePath((cur) => (cur === fromPath ? toPath : cur));
  }, []);

  const handleRenameInline = async (fromPath: string, newBaseName: string, isDirectory: boolean) => {
    let finalName = newBaseName.trim();
    if (!isDirectory && !/\.html?$/i.test(finalName)) finalName += '.html';
    const parent = fromPath.includes('/') ? fromPath.slice(0, fromPath.lastIndexOf('/')) : '';
    const toPath = parent ? `${parent}/${finalName}` : finalName;
    if (toPath === fromPath) return;

    try {
      const res = await api.renameOrMove(fromPath, toPath);
      setVault(res.vault);
      syncMovedPaths(res.fromPath, res.toPath);
      notify('success', `已重命名为 ${finalName}`);
    } catch (e) {
      notify('error', '重命名失败', (e as Error).message);
    }
  };

  const handleMoveNode = async (fromPath: string, targetFolder: string) => {
    const baseName = fromPath.split('/').pop() || fromPath;
    const toPath = targetFolder ? `${targetFolder}/${baseName}` : baseName;
    if (toPath === fromPath) return;

    try {
      const res = await api.renameOrMove(fromPath, toPath);
      setVault(res.vault);
      syncMovedPaths(res.fromPath, res.toPath);
      notify('success', `已移动至 ${targetFolder || 'Vault 根目录'}`);
    } catch (e) {
      notify('error', '移动失败', (e as Error).message);
    }
  };

  const handleDeleteNode = (node: VaultTreeNode) => {
    setConfirmDialog({
      title: node.isDirectory ? `删除文件夹「${node.name}」？` : `删除页面「${node.name}」？`,
      message: node.isDirectory
        ? '该文件夹及其包含的所有子文件将被永久删除，此操作不可撤销。'
        : `确定要永久删除 ${node.relativePath} 吗？`,
      danger: true,
      primaryLabel: '确认删除',
      onPrimary: async () => {
        try {
          const res = await api.deletePath(node.relativePath);
          setVault(res.vault);
          const prefix = `${node.relativePath}/`;
          setOpenTabs((prev) => {
            const next = prev.filter((t) => t.path !== node.relativePath && !t.path.startsWith(prefix));
            if (activeTabPathRef.current && !next.some((t) => t.path === activeTabPathRef.current)) {
              setActiveTabPath(next[0]?.path ?? null);
            }
            return next;
          });
          notify('success', `已删除 ${node.name}`);
        } catch (e) {
          notify('error', '删除失败', (e as Error).message);
        }
      },
    });
  };

  const handleTogglePin = async (path: string) => {
    try {
      const openTab = openTabsRef.current.find((t) => t.path === path);
      const res = await api.togglePin(path, openTab?.isDirty ? openTab.content : undefined);
      setVault(res.vault);
      setOpenTabs((prev) =>
        prev.map((t) =>
          t.path === path
            ? {
                ...t,
                meta: res.meta,
                content: t.isDirty ? t.content : res.html,
                savedContent: res.html,
              }
            : t
        )
      );
      setEditorExternalVersion((v) => v + 1);
      notify('success', res.meta.pinned ? `已置顶 ${res.meta.title}` : `已取消置顶 ${res.meta.title}`);
    } catch (e) {
      notify('error', '置顶操作失败', (e as Error).message);
    }
  };

  const handleDuplicateFile = async (path: string) => {
    try {
      const res = await api.duplicateFile(path);
      setVault(res.vault);
      notify('success', `已创建副本：${res.path}`);
      await openFile(res.path);
    } catch (e) {
      notify('error', '创建副本失败', (e as Error).message);
    }
  };

  const handleSaveMeta = async (path: string, meta: HtmlDocumentMeta) => {
    try {
      const openTab = openTabsRef.current.find((t) => t.path === path);
      const res = await api.updateMeta({
        path,
        meta,
        currentHtml: openTab?.content,
      });
      setVault(res.vault);
      setOpenTabs((prev) =>
        prev.map((t) =>
          t.path === path
            ? {
                ...t,
                title: res.meta.title || t.title,
                meta: res.meta,
                content: res.html,
                savedContent: res.html,
                isDirty: false,
                previewRevision: Date.now(),
              }
            : t
        )
      );
      setEditorExternalVersion((v) => v + 1);
      notify('success', '页面属性与标签已保存');
    } catch (e) {
      notify('error', '保存属性失败', (e as Error).message);
    }
  };

  const handleScrapeSubmit = async (payload: { url: string; folder: string; title?: string; tags: string[] }) => {
    try {
      const res = await api.scrapeUrl(payload);
      setVault(res.vault);
      notify(
        res.warning ? 'warning' : 'success',
        `已抓取：${res.title}`,
        res.warning || `内联 ${res.inlinedStylesheets} 个样式表、${res.inlinedImages} 张图片`
      );
      await openFile(res.path);
    } catch (e) {
      notify('error', '抓取网页失败', (e as Error).message);
      throw e;
    }
  };

  // ═══════ Git Pull / Push（含代理 TLS 回退确认弹窗） ═══════

  const promptAllowTlsHost = useCallback(
    (host?: string | null) => {
      if (!host) return;
      setConfirmDialog({
        title: `放行本机代理主机 ${host}？`,
        message: `检测到本机 HTTPS 代理导致 ${host} 证书吊销检查失败，本次已临时放宽校验才成功。是否将该主机写入此 Vault 的代理兼容列表？`,
        primaryLabel: '永久放行此主机',
        secondaryLabel: '仅本次放宽',
        onPrimary: async () => {
          const res = await api.gitAllowTlsHost(host);
          setGit(res.overview);
          notify('info', `已将 ${host} 加入本机代理兼容列表`);
        },
        onSecondary: () => {},
      });
    },
    [notify]
  );

  const handleGitPull = useCallback(async () => {
    setIsSyncing(true);
    try {
      const res = await api.gitPull();
      setGit(res.overview);
      setVault(res.vault);
      if (res.success) {
        notify('success', res.message);
        await refreshVault(true);
        promptAllowTlsHost(res.insecureTlsSuggestion);
      } else {
        notify('error', 'Pull 未完成', res.message);
        if (res.overview.hasConflicts) {
          setGitModal({ open: true, tab: 'changes' });
        }
      }
    } catch (e) {
      notify('error', 'Pull 失败', (e as Error).message);
    } finally {
      setIsSyncing(false);
    }
  }, [notify, refreshVault, promptAllowTlsHost]);

  const handleGitPush = useCallback(async () => {
    setIsSyncing(true);
    try {
      const res = await api.gitPush();
      setGit(res.overview);
      if (res.success) {
        notify('success', res.message);
        promptAllowTlsHost(res.insecureTlsSuggestion);
      } else {
        notify('error', 'Push 失败', res.message);
      }
    } catch (e) {
      notify('error', 'Push 失败', (e as Error).message);
    } finally {
      setIsSyncing(false);
    }
  }, [notify, promptAllowTlsHost]);

  // ═══════ 全局快捷键分发（同时接收预览 iframe 转发来的快捷键） ═══════

  const executeShortcut = useCallback(
    (combo: string) => {
      switch (combo) {
        case 'ctrl+s':
          void saveTab();
          break;
        case 'ctrl+k':
        case 'ctrl+p':
          setPaletteOpen((v) => !v);
          break;
        case 'ctrl+o':
          pickVault();
          break;
        case 'ctrl+n':
          if (vaultRef.current.isOpen) setNewFileModal({ open: true, folder: '' });
          break;
        case 'ctrl+w':
          if (activeTabPathRef.current) requestCloseTab(activeTabPathRef.current);
          break;
        case 'ctrl+b':
          updateSettings({ sidebarCollapsed: !settingsRef.current.sidebarCollapsed });
          break;
        case 'ctrl+`':
          setTerminalOpen((v) => !v);
          break;
        case 'ctrl+1':
          setViewMode('source');
          break;
        case 'ctrl+2':
          setViewMode('split');
          break;
        case 'ctrl+3':
          setViewMode('preview');
          break;
        case 'ctrl+shift+f':
          if (settingsRef.current.sidebarCollapsed) updateSettings({ sidebarCollapsed: false });
          setSidebarTab('search');
          break;
        case 'ctrl+shift+b':
          if (activeTabPathRef.current) void api.openExternal(activeTabPathRef.current);
          break;
        case 'ctrl+shift+c':
          if (vaultRef.current.isOpen) setGitModal({ open: true, tab: 'changes' });
          break;
        case 'ctrl+shift+h':
          if (vaultRef.current.isOpen) setGitModal({ open: true, tab: 'history' });
          break;
        case 'ctrl+shift+l':
          if (vaultRef.current.isOpen) void handleGitPull();
          break;
        case 'ctrl+shift+p':
          if (vaultRef.current.isOpen) void handleGitPush();
          break;
        case 'f5':
          void refreshVault(true);
          notify('info', '已刷新 Vault 文件树');
          break;
      }
    },
    [saveTab, pickVault, requestCloseTab, updateSettings, setViewMode, handleGitPull, handleGitPush, refreshVault, notify]
  );

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      const target = e.target as HTMLElement | null;
      const inInput = target && (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA' || target.isContentEditable);

      if (e.key === 'F2' && !inInput && selectedNodePath) {
        e.preventDefault();
        setRenamingPath(selectedNodePath);
        return;
      }

      if (e.key === 'Delete' && !inInput && selectedNodePath && !target?.closest('.monaco-editor') && !target?.closest('.xterm')) {
        const findNode = (nodes: VaultTreeNode[]): VaultTreeNode | null => {
          for (const n of nodes) {
            if (n.relativePath === selectedNodePath) return n;
            if (n.isDirectory) {
              const hit = findNode(n.children);
              if (hit) return hit;
            }
          }
          return null;
        };
        const node = findNode(vaultRef.current.tree);
        if (node) {
          e.preventDefault();
          handleDeleteNode(node);
          return;
        }
      }

      const parts: string[] = [];
      if (e.ctrlKey || e.metaKey) parts.push('ctrl');
      if (e.shiftKey) parts.push('shift');
      parts.push(e.key.toLowerCase());
      const combo = parts.join('+');

      const handled = [
        'f5',
        'ctrl+s',
        'ctrl+k',
        'ctrl+p',
        'ctrl+o',
        'ctrl+n',
        'ctrl+w',
        'ctrl+b',
        'ctrl+`',
        'ctrl+1',
        'ctrl+2',
        'ctrl+3',
        'ctrl+shift+f',
        'ctrl+shift+b',
        'ctrl+shift+c',
        'ctrl+shift+h',
        'ctrl+shift+l',
        'ctrl+shift+p',
      ];
      if (handled.includes(combo)) {
        e.preventDefault();
        executeShortcut(combo);
      }
    };

    window.addEventListener('keydown', onKeyDown, true);
    return () => window.removeEventListener('keydown', onKeyDown, true);
  }, [executeShortcut, selectedNodePath]);

  // 关闭标签页右键菜单
  useEffect(() => {
    if (!tabContextMenu) return;
    const close = () => setTabContextMenu(null);
    window.addEventListener('mousedown', close);
    return () => window.removeEventListener('mousedown', close);
  }, [tabContextMenu]);

  // ═══════ 拖拽调整侧栏 & 分屏宽度 ═══════

  const startSidebarResize = (e: React.MouseEvent) => {
    e.preventDefault();
    setIsDraggingSplit(true);
    const startX = e.clientX;
    const startW = settings.sidebarWidth;
    let latestW = startW;
    const onMove = (ev: MouseEvent) => {
      latestW = Math.max(190, Math.min(480, startW + (ev.clientX - startX)));
      setSettings((s) => ({ ...s, sidebarWidth: latestW }));
    };
    const onUp = () => {
      setIsDraggingSplit(false);
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
      api.patchSettings({ sidebarWidth: latestW }).catch(() => {});
    };
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
  };

  const startEditorSplitResize = (e: React.MouseEvent) => {
    e.preventDefault();
    setIsDraggingSplit(true);
    const container = workspaceRef.current;
    if (!container) return;
    const rect = container.getBoundingClientRect();
    const onMove = (ev: MouseEvent) => {
      const ratio = Math.max(0.2, Math.min(0.8, (ev.clientX - rect.left) / rect.width));
      setSplitRatio(ratio);
    };
    const onUp = () => {
      setIsDraggingSplit(false);
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
    };
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
  };

  // ═══════ 命令面板动作表 ═══════

  const paletteActions = useMemo<PaletteCommand[]>(() => {
    const list: PaletteCommand[] = [
      { id: 'act:open-vault', label: '打开或切换 Vault 文件夹', shortcut: 'Ctrl+O', category: 'action', run: pickVault },
      { id: 'act:toggle-sidebar', label: '展开 / 收起侧边栏', shortcut: 'Ctrl+B', category: 'action', run: () => updateSettings({ sidebarCollapsed: !settings.sidebarCollapsed }) },
      { id: 'act:toggle-term', label: '打开 / 收起集成终端 (ConPTY)', shortcut: 'Ctrl+`', category: 'action', run: () => setTerminalOpen((v) => !v) },
    ];
    if (vault.isOpen) {
      list.push(
        { id: 'act:new-file', label: '新建 HTML 页面（支持选择模板）', shortcut: 'Ctrl+N', category: 'action', run: () => setNewFileModal({ open: true, folder: '' }) },
        { id: 'act:new-folder', label: '新建文件夹', category: 'action', run: () => setNewFolderModal({ open: true, parent: '' }) },
        { id: 'act:scrape', label: '从网页 URL 抓取并内联保存', category: 'action', run: () => setScrapeModal({ open: true, folder: '' }) },
        { id: 'act:search', label: '全文内容搜索', shortcut: 'Ctrl+Shift+F', category: 'action', run: () => { updateSettings({ sidebarCollapsed: false }); setSidebarTab('search'); } },
        { id: 'act:mode-source', label: '视图模式：纯源码', shortcut: 'Ctrl+1', category: 'action', run: () => setViewMode('source') },
        { id: 'act:mode-split', label: '视图模式：源码 + 实时预览分屏', shortcut: 'Ctrl+2', category: 'action', run: () => setViewMode('split') },
        { id: 'act:mode-preview', label: '视图模式：沉浸预览', shortcut: 'Ctrl+3', category: 'action', run: () => setViewMode('preview') },
        { id: 'act:git-changes', label: 'Git：查看变更与提交', shortcut: 'Ctrl+Shift+C', category: 'action', run: () => setGitModal({ open: true, tab: 'changes' }) },
        { id: 'act:git-history', label: 'Git：查看提交历史与 Diff', shortcut: 'Ctrl+Shift+H', category: 'action', run: () => setGitModal({ open: true, tab: 'history' }) },
        { id: 'act:git-config', label: 'Git：配置远程仓库与 Token', category: 'action', run: () => setGitModal({ open: true, tab: 'config' }) },
        { id: 'act:git-pull', label: 'Git：Pull 拉取远程更新', shortcut: 'Ctrl+Shift+L', category: 'action', run: () => void handleGitPull() },
        { id: 'act:git-push', label: 'Git：Push 推送到远程', shortcut: 'Ctrl+Shift+P', category: 'action', run: () => void handleGitPush() },
        { id: 'act:refresh', label: '刷新 Vault 文件树', shortcut: 'F5', category: 'action', run: () => void refreshVault(true) }
      );
    }
    if (activeTab) {
      list.push(
        { id: 'act:save', label: `保存当前页面 (${activeTab.title})`, shortcut: 'Ctrl+S', category: 'action', run: () => void saveTab() },
        { id: 'act:meta', label: '编辑当前页面标题、标签与属性', category: 'action', run: () => setMetaDrawerOpen((v) => !v) },
        { id: 'act:browser', label: '在系统默认浏览器中打开当前页面', shortcut: 'Ctrl+Shift+B', category: 'action', run: () => void api.openExternal(activeTab.path) }
      );
    }
    return list;
  }, [vault.isOpen, activeTab, settings.sidebarCollapsed, pickVault, updateSettings, setViewMode, handleGitPull, handleGitPush, refreshVault, saveTab]);

  // ═══════ 8 方向隐形原生窗口调整手柄（无边框 WebView2 全边缘丝滑缩放） ═══════

  const ResizeEdges = !isMaximized ? (
    <>
      <div onMouseDown={() => postNative({ type: 'window:resize', edge: 'n' })} className="fixed top-0 right-2 left-2 z-50 h-[4px] cursor-ns-resize" />
      <div onMouseDown={() => postNative({ type: 'window:resize', edge: 's' })} className="fixed right-2 bottom-0 left-2 z-50 h-[4px] cursor-ns-resize" />
      <div onMouseDown={() => postNative({ type: 'window:resize', edge: 'w' })} className="fixed top-2 bottom-2 left-0 z-50 w-[4px] cursor-ew-resize" />
      <div onMouseDown={() => postNative({ type: 'window:resize', edge: 'e' })} className="fixed top-2 right-0 bottom-2 z-50 w-[4px] cursor-ew-resize" />
      <div onMouseDown={() => postNative({ type: 'window:resize', edge: 'nw' })} className="fixed top-0 left-0 z-50 h-2.5 w-2.5 cursor-nwse-resize" />
      <div onMouseDown={() => postNative({ type: 'window:resize', edge: 'ne' })} className="fixed top-0 right-0 z-50 h-2.5 w-2.5 cursor-nesw-resize" />
      <div onMouseDown={() => postNative({ type: 'window:resize', edge: 'sw' })} className="fixed bottom-0 left-0 z-50 h-2.5 w-2.5 cursor-nesw-resize" />
      <div onMouseDown={() => postNative({ type: 'window:resize', edge: 'se' })} className="fixed right-0 bottom-0 z-50 h-2.5 w-2.5 cursor-nwse-resize" />
    </>
  ) : null;

  if (booting) {
    return (
      <div className="flex h-full w-full items-center justify-center" style={{ backgroundColor: 'var(--wf-bg)', color: 'var(--wf-text-dim)' }}>
        正在启动 WebForge…
      </div>
    );
  }

  if (bootError) {
    return (
      <div className="flex h-full w-full flex-col items-center justify-center p-6 text-center" style={{ backgroundColor: 'var(--wf-bg)' }}>
        <div className="text-[15px] font-semibold" style={{ color: 'var(--wf-error)' }}>连接本地服务失败</div>
        <div className="mt-2 max-w-md text-[12px]" style={{ color: 'var(--wf-text-dim)' }}>{bootError}</div>
      </div>
    );
  }

  const showEditor = settings.viewMode === 'source' || settings.viewMode === 'split';
  const showPreview = settings.viewMode === 'preview' || settings.viewMode === 'split';

  return (
    <div
      className="flex h-full w-full flex-col overflow-hidden"
      style={{ backgroundColor: 'var(--wf-bg)', color: 'var(--wf-text)' }}
    >
      {ResizeEdges}

      {/* ═══════════ 1. 顶部无边框集成标题栏 ═══════════ */}
      <TitleBar
        vault={vault}
        git={git}
        recentVaults={settings.recentVaults}
        activeTheme={activeTheme}
        sidebarCollapsed={settings.sidebarCollapsed}
        terminalOpen={terminalOpen}
        isMaximized={isMaximized}
        isSyncing={isSyncing}
        onToggleSidebar={() => updateSettings({ sidebarCollapsed: !settings.sidebarCollapsed })}
        onPickVault={pickVault}
        onOpenVault={openVaultByPath}
        onRevealVault={() => void api.revealInExplorer('')}
        onOpenCommandPalette={() => setPaletteOpen(true)}
        onSelectTheme={(themeId) => updateSettings({ themeId })}
        onToggleTerminal={() => setTerminalOpen((v) => !v)}
        onOpenGitModal={(tab) => setGitModal({ open: true, tab })}
        onGitPull={() => void handleGitPull()}
        onGitPush={() => void handleGitPush()}
      />

      {/* ═══════════ 2. 主体工作区 ═══════════ */}
      <div className="flex min-h-0 flex-1 overflow-hidden">
        {/* 左侧可折叠、可拖拽调整宽度的侧边栏 */}
        {!settings.sidebarCollapsed && (
          <>
            <Sidebar
              vault={vault}
              width={settings.sidebarWidth}
              activeTab={sidebarTab}
              activeFilePath={activeTabPath}
              selectedNodePath={selectedNodePath}
              selectedTag={selectedTag}
              searchScope={searchScope}
              onTabChange={setSidebarTab}
              onSelectNode={(n) => setSelectedNodePath(n.relativePath)}
              onOpenFile={(p) => void openFile(p)}
              onCreateFile={(folder) => setNewFileModal({ open: true, folder })}
              onCreateFolder={(parent) => setNewFolderModal({ open: true, parent })}
              onOpenScrape={(folder) => setScrapeModal({ open: true, folder })}
              onRefresh={() => {
                void refreshVault(true);
                notify('info', '文件树已刷新');
              }}
              onRenameInline={handleRenameInline}
              onMoveNode={handleMoveNode}
              onDeleteNode={handleDeleteNode}
              onTogglePin={(p) => void handleTogglePin(p)}
              onDuplicateFile={(p) => void handleDuplicateFile(p)}
              onOpenMetadata={(p) => {
                void openFile(p).then(() => setMetaDrawerOpen(true));
              }}
              onOpenExternal={(p) => void api.openExternal(p)}
              onRevealInExplorer={(p) => void api.revealInExplorer(p)}
              onSelectTag={setSelectedTag}
              onSetSearchScope={setSearchScope}
              onPickVault={pickVault}
              renamingPath={renamingPath}
              onSetRenamingPath={setRenamingPath}
            />
            <div
              onMouseDown={startSidebarResize}
              className="w-[4px] shrink-0 cursor-col-resize bg-transparent transition-colors hover:bg-[var(--wf-accent)]"
            />
          </>
        )}

        {/* 中间：标签栏 + 编辑器/预览分屏 + 属性侧栏 + 底部真实终端 */}
        <div className="flex min-w-0 flex-1 flex-col overflow-hidden">
          {/* 标签栏 + 文档视图控制 */}
          {openTabs.length > 0 && (
            <div
              className="flex h-[36px] shrink-0 items-center justify-between border-b pr-2"
              style={{ backgroundColor: 'var(--wf-sidebar)', borderColor: 'var(--wf-border)' }}
            >
              {/* 可横向滚动的现代标签栏（明确高亮活跃标签！） */}
              <div
                className="flex h-full min-w-0 flex-1 items-end overflow-x-auto"
                onWheel={(e) => {
                  if (Math.abs(e.deltaY) > 0) {
                    e.currentTarget.scrollLeft += e.deltaY;
                  }
                }}
              >
                {openTabs.map((tab) => {
                  const active = tab.path === activeTabPath;
                  return (
                    <div
                      key={tab.path}
                      onClick={() => {
                        setActiveTabPath(tab.path);
                        setSelectedNodePath(tab.path);
                      }}
                      onMouseDown={(e) => {
                        if (e.button === 1) {
                          e.preventDefault();
                          requestCloseTab(tab.path);
                        }
                      }}
                      onContextMenu={(e) => {
                        e.preventDefault();
                        setTabContextMenu({ x: e.clientX, y: e.clientY, path: tab.path });
                      }}
                      title={tab.path}
                      className="group relative flex h-full max-w-[200px] min-w-[100px] shrink-0 cursor-pointer items-center gap-1.5 border-r px-3 transition-colors"
                      style={{
                        borderColor: 'var(--wf-border)',
                        backgroundColor: active ? 'var(--wf-bg)' : 'transparent',
                        color: active ? 'var(--wf-text)' : 'var(--wf-text-dim)',
                      }}
                    >
                      {/* 活跃标签顶部精致色条 */}
                      {active && (
                        <span
                          className="absolute top-0 right-0 left-0 h-[2px]"
                          style={{ backgroundColor: 'var(--wf-accent)' }}
                        />
                      )}
                      <FileCode2
                        className="h-3.5 w-3.5 shrink-0"
                        style={{ color: active ? 'var(--wf-accent)' : 'var(--wf-text-muted)' }}
                      />
                      <span className={`min-w-0 flex-1 truncate text-[12px] ${active ? 'font-medium' : ''}`}>
                        {tab.title}
                      </span>
                      {tab.isDirty && (
                        <span
                          className="h-2 w-2 shrink-0 rounded-full"
                          style={{ backgroundColor: 'var(--wf-warning)' }}
                          title="有未保存修改"
                        />
                      )}
                      <button
                        type="button"
                        onClick={(e) => {
                          e.stopPropagation();
                          requestCloseTab(tab.path);
                        }}
                        title="关闭标签页 (Ctrl+W)"
                        className="flex h-4 w-4 shrink-0 items-center justify-center rounded opacity-60 transition-opacity hover:bg-[var(--wf-hover)] hover:opacity-100"
                      >
                        <X className="h-3 w-3" />
                      </button>
                    </div>
                  );
                })}
              </div>

              {/* 右侧文档动作组：清晰三段视图切换器 + 自动换行 + 保存 + 属性 + 外部浏览器 */}
              {activeTab && (
                <div className="ml-2 flex shrink-0 items-center gap-1.5">
                  {/* 清晰的 3 态分段控制器：源码 | 分屏 | 预览 */}
                  <div
                    className="flex items-center rounded-lg p-0.5 text-[11px]"
                    style={{ backgroundColor: 'var(--wf-bg)', border: '1px solid var(--wf-border)' }}
                  >
                    {(
                      [
                        { id: 'source', label: '源码', icon: Code2, tip: '纯源码编辑 (Ctrl+1)' },
                        { id: 'split', label: '分屏', icon: Columns2, tip: '源码 + 实时预览 (Ctrl+2)' },
                        { id: 'preview', label: '预览', icon: Eye, tip: '沉浸预览 (Ctrl+3)' },
                      ] as const
                    ).map((m) => {
                      const Icon = m.icon;
                      const active = settings.viewMode === m.id;
                      return (
                        <button
                          key={m.id}
                          type="button"
                          onClick={() => setViewMode(m.id)}
                          title={m.tip}
                          className="flex items-center gap-1 rounded-md px-2 py-0.5 font-medium transition-all"
                          style={{
                            backgroundColor: active ? 'var(--wf-accent-soft)' : 'transparent',
                            color: active ? 'var(--wf-accent)' : 'var(--wf-text-dim)',
                          }}
                        >
                          <Icon className="h-3 w-3" />
                          <span>{m.label}</span>
                        </button>
                      );
                    })}
                  </div>

                  {showEditor && (
                    <button
                      type="button"
                      onClick={() => updateSettings({ editorWordWrap: !settings.editorWordWrap })}
                      title={settings.editorWordWrap ? '关闭自动换行' : '开启自动换行'}
                      className="flex h-6 w-6 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
                      style={{
                        color: settings.editorWordWrap ? 'var(--wf-accent)' : 'var(--wf-text-muted)',
                      }}
                    >
                      <WrapText className="h-3.5 w-3.5" />
                    </button>
                  )}

                  <button
                    type="button"
                    onClick={() => void saveTab(activeTab.path)}
                    title="保存 (Ctrl+S)"
                    className="flex h-6 items-center gap-1 rounded-md px-2 text-[11.5px] font-medium transition-all hover:opacity-90"
                    style={{
                      backgroundColor: activeTab.isDirty ? 'var(--wf-accent)' : 'transparent',
                      color: activeTab.isDirty ? 'var(--wf-accent-fg)' : 'var(--wf-text-dim)',
                    }}
                  >
                    <Save className="h-3.5 w-3.5" />
                    <span>{activeTab.isDirty ? '保存' : ''}</span>
                  </button>

                  <button
                    type="button"
                    onClick={() => setMetaDrawerOpen((v) => !v)}
                    title="编辑页面标题、标签与属性"
                    className="flex h-6 items-center gap-1 rounded-md px-2 text-[11.5px] transition-colors hover:bg-[var(--wf-hover)]"
                    style={{
                      backgroundColor: metaDrawerOpen ? 'var(--wf-accent-soft)' : 'transparent',
                      color: metaDrawerOpen ? 'var(--wf-accent)' : 'var(--wf-text-dim)',
                    }}
                  >
                    <Info className="h-3.5 w-3.5" />
                    <span>属性</span>
                  </button>

                  <button
                    type="button"
                    onClick={() => void api.openExternal(activeTab.path)}
                    title="在系统默认浏览器中打开 (Ctrl+Shift+B)"
                    className="flex h-6 w-6 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
                    style={{ color: 'var(--wf-text-dim)' }}
                  >
                    <ExternalLink className="h-3.5 w-3.5" />
                  </button>
                </div>
              )}
            </div>
          )}

          {/* 编辑/预览主容器 + 右侧属性抽屉 */}
          <div className="flex min-h-0 flex-1 overflow-hidden">
            {!activeTab ? (
              <WelcomeView
                vault={vault}
                recentVaults={settings.recentVaults}
                onPickVault={pickVault}
                onOpenVault={openVaultByPath}
                onNewFile={() => setNewFileModal({ open: true, folder: '' })}
                onScrapeUrl={() => setScrapeModal({ open: true, folder: '' })}
                onOpenCommandPalette={() => setPaletteOpen(true)}
                onOpenFile={(p) => void openFile(p)}
              />
            ) : (
              <div ref={workspaceRef} className="flex min-h-0 min-w-0 flex-1 overflow-hidden">
                {/* Monaco 源码区 */}
                {showEditor && (
                  <div
                    className="min-h-0 overflow-hidden"
                    style={{ width: showPreview ? `${splitRatio * 100}%` : '100%' }}
                  >
                    <MonacoCodeEditor
                      tabPath={activeTab.path}
                      content={activeTab.content}
                      externalVersion={editorExternalVersion}
                      openTabPaths={openTabs.map((t) => t.path)}
                      theme={activeTheme}
                      fontSize={settings.editorFontSize}
                      wordWrap={settings.editorWordWrap}
                      minimap={settings.editorMinimap}
                      visible={showEditor}
                      onChange={handleEditorChange}
                      onSaveShortcut={() => void saveTab()}
                      onCursorChange={(line, column) => setCursorPos({ line, column })}
                    />
                  </div>
                )}

                {/* 分屏拖拽手柄 */}
                {showEditor && showPreview && (
                  <div
                    onMouseDown={startEditorSplitResize}
                    className="w-[5px] shrink-0 cursor-col-resize border-x bg-transparent transition-colors hover:bg-[var(--wf-accent)]"
                    style={{ borderColor: 'var(--wf-border)' }}
                  />
                )}

                {/* 隔离预览区 */}
                {showPreview && (
                  <div className="min-h-0 min-w-0 flex-1 overflow-hidden">
                    <PreviewPane
                      filePath={activeTab.path}
                      revision={activeTab.previewRevision}
                      viewport={settings.previewViewport}
                      isDraggingSplitter={isDraggingSplit}
                      onViewportChange={(vp) => updateSettings({ previewViewport: vp })}
                      onReload={() => {
                        if (activeTab.isDirty) {
                          pushPreviewBuffer(activeTab.path, activeTab.content);
                        } else {
                          setOpenTabs((prev) =>
                            prev.map((t) => (t.path === activeTab.path ? { ...t, previewRevision: Date.now() } : t))
                          );
                        }
                      }}
                      onOpenExternal={() => void api.openExternal(activeTab.path)}
                      onOpenVaultFile={(p) => void openFile(p)}
                      onOpenVaultExternal={(p) => void api.openExternal(p)}
                      onForwardedShortcut={executeShortcut}
                    />
                  </div>
                )}
              </div>
            )}

            {/* 右侧页面属性与标签编辑面板 */}
            <MetadataDrawer
              visible={metaDrawerOpen}
              tab={activeTab}
              allTags={vault.tags}
              onSaveMeta={handleSaveMeta}
              onClose={() => setMetaDrawerOpen(false)}
            />
          </div>

          {/* 底部真实 Windows ConPTY 集成终端 */}
          <TerminalDrawer
            visible={terminalOpen}
            height={settings.terminalHeight}
            shell={settings.terminalShell}
            theme={activeTheme}
            vaultPath={vault.vaultPath}
            onChangeShell={(sh) => updateSettings({ terminalShell: sh })}
            onResizeHeight={(h) => updateSettings({ terminalHeight: h })}
            onClose={() => setTerminalOpen(false)}
          />
        </div>
      </div>

      {/* ═══════════ 3. 精致底部状态栏 ═══════════ */}
      <footer
        className="flex h-[24px] shrink-0 items-center justify-between border-t px-3 text-[11px] select-none"
        style={{
          backgroundColor: 'var(--wf-sidebar)',
          borderColor: 'var(--wf-border)',
          color: 'var(--wf-text-muted)',
        }}
      >
        <div className="flex min-w-0 items-center gap-3">
          {vault.isOpen ? (
            <>
              <span className="truncate font-medium" style={{ color: 'var(--wf-text-dim)' }}>
                {vault.fileCount} 页面 · {vault.tags.length} 标签
              </span>
              {activeTab && (
                <span className="truncate font-mono text-[10.5px]">
                  {activeTab.path}
                </span>
              )}
            </>
          ) : (
            <span>未打开 Vault · 按 Ctrl+O 选择收藏目录</span>
          )}
        </div>

        <div className="flex shrink-0 items-center gap-3">
          {activeTab && showEditor && (
            <span className="font-mono text-[10.5px]">
              Ln {cursorPos.line}, Col {cursorPos.column}
            </span>
          )}
          <span
            className="flex items-center gap-1 font-mono text-[10.5px]"
            title={`浏览器扩展本地接口已就绪 (http://127.0.0.1:${apiPort})`}
          >
            <Radio className="h-3 w-3" style={{ color: 'var(--wf-success)' }} />
            :{apiPort}
          </span>
          <span className="font-semibold" style={{ color: 'var(--wf-accent)' }}>
            WebForge v3.0
          </span>
        </div>
      </footer>

      {/* ═══════════ 4. 标签页右键菜单 ═══════════ */}
      {tabContextMenu && (
        <div
          className="wf-animate-pop fixed z-50 w-44 rounded-xl border p-1 shadow-2xl"
          style={{
            left: Math.min(tabContextMenu.x, window.innerWidth - 190),
            top: Math.min(tabContextMenu.y, window.innerHeight - 170),
            backgroundColor: 'var(--wf-surface)',
            borderColor: 'var(--wf-border-strong)',
          }}
          onMouseDown={(e) => e.stopPropagation()}
        >
          {[
            { label: '关闭标签页', run: () => requestCloseTab(tabContextMenu.path) },
            {
              label: '关闭其他标签页',
              run: () => {
                const others = openTabsRef.current.filter((t) => t.path !== tabContextMenu.path);
                guardDirtyAction(others, '关闭其他标签页前保存修改？', () => {
                  others.forEach((o) => forceCloseTab(o.path));
                });
              },
            },
            {
              label: '关闭右侧标签页',
              run: () => {
                const idx = openTabsRef.current.findIndex((t) => t.path === tabContextMenu.path);
                const right = idx >= 0 ? openTabsRef.current.slice(idx + 1) : [];
                guardDirtyAction(right, '关闭右侧标签页前保存修改？', () => {
                  right.forEach((o) => forceCloseTab(o.path));
                });
              },
            },
            { label: '在浏览器中打开', run: () => void api.openExternal(tabContextMenu.path) },
            {
              label: '复制相对路径',
              run: () => {
                void navigator.clipboard.writeText(tabContextMenu.path);
                notify('info', '已复制路径', tabContextMenu.path);
              },
            },
          ].map((item) => (
            <button
              key={item.label}
              type="button"
              onClick={() => {
                setTabContextMenu(null);
                item.run();
              }}
              className="w-full rounded-lg px-2.5 py-1.5 text-left text-[12px] transition-colors hover:bg-[var(--wf-hover)]"
            >
              {item.label}
            </button>
          ))}
        </div>
      )}

      {/* ═══════════ 5. 现代弹窗与浮层系统 ═══════════ */}
      <CommandPalette
        open={paletteOpen}
        files={vault.files}
        actions={paletteActions}
        onOpenFile={(p) => void openFile(p)}
        onSelectTheme={(themeId) => updateSettings({ themeId })}
        onClose={() => setPaletteOpen(false)}
      />

      <NewFileModal
        open={newFileModal.open}
        defaultFolder={newFileModal.folder}
        folders={vault.folders}
        templates={vault.templates}
        onSubmit={handleCreateFile}
        onClose={() => setNewFileModal({ open: false, folder: '' })}
      />

      <NewFolderModal
        open={newFolderModal.open}
        defaultParent={newFolderModal.parent}
        folders={vault.folders}
        onSubmit={handleCreateFolder}
        onClose={() => setNewFolderModal({ open: false, parent: '' })}
      />

      <ScrapeModal
        open={scrapeModal.open}
        defaultFolder={scrapeModal.folder}
        folders={vault.folders}
        onSubmit={handleScrapeSubmit}
        onClose={() => setScrapeModal({ open: false, folder: '' })}
      />

      <GitModal
        open={gitModal.open}
        initialTab={gitModal.tab}
        vault={vault}
        git={git}
        isSyncing={isSyncing}
        onClose={() => setGitModal((g) => ({ ...g, open: false }))}
        onGitUpdated={(ov, updatedVault) => {
          setGit(ov);
          if (updatedVault) setVault(updatedVault);
        }}
        onPull={handleGitPull}
        onPush={handleGitPush}
        onNotify={notify}
      />

      <ConfirmModal state={confirmDialog} onClose={() => setConfirmDialog(null)} />
      <ToastStack toasts={toasts} onDismiss={(id) => setToasts((prev) => prev.filter((t) => t.id !== id))} />
    </div>
  );
};
