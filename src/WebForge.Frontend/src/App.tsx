import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  Code2,
  Columns2,
  ExternalLink,
  Eye,
  FileCode2,
  Info,
  Save,
  X,
  Radio,
} from 'lucide-react';
import { api, ApiError, getBootConfig, postNative, setApiVaultId } from './api';
import { applyThemeToDocument, getThemeById } from './themes';
import type {
  AppSettings,
  GitOverview,
  HtmlDocumentMeta,
  ImportResult,
  OpenTab,
  SavedDocument,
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
import { UpdateDialog } from './components/UpdateDialog';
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

const WEBFORGE_METADATA = /^[\uFEFF\s]*<?<!--webforge\s*\r?\n[\s\S]*?-->/;

function replaceDocumentMetadata(draft: string, saved: string) {
  const block = saved.match(WEBFORGE_METADATA)?.[0];
  if (!block) return draft;
  return WEBFORGE_METADATA.test(draft)
    ? draft.replace(WEBFORGE_METADATA, () => block)
    : `${block}\n${draft}`;
}

export const App: React.FC = () => {
  const [booting, setBooting] = useState(true);
  const [bootError, setBootError] = useState<string | null>(null);
  const [apiPort, setApiPort] = useState(getBootConfig().apiPort);
  const [version, setVersion] = useState(getBootConfig().version);
  const [settings, setSettings] = useState<AppSettings>(DEFAULT_SETTINGS);
  const [vault, setVault] = useState<VaultSnapshot>(EMPTY_VAULT);
  const [git, setGit] = useState<GitOverview | null>(null);
  const [isMaximized, setIsMaximized] = useState(getBootConfig().maximized);

  // 工作区核心状态
  const [openTabs, setOpenTabsState] = useState<OpenTab[]>([]);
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
  const [contentRevision, setContentRevision] = useState(0);
  const [searchTextRequest, setSearchTextRequest] = useState<{ query: string }>();
  const [mainWidth, setMainWidth] = useState(window.innerWidth);
  const [narrowSplitView, setNarrowSplitView] = useState<'source' | 'preview'>('source');
  const [renamingPath, setRenamingPath] = useState<string | null>(null);
  const [metaDrawerOpen, setMetaDrawerOpen] = useState(false);
  const [terminalOpen, setTerminalOpen] = useState(false);
  const [isSyncing, setIsSyncing] = useState(false);
  const [switchingVault, setSwitchingVault] = useState(false);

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
  const [updateDialog, setUpdateDialog] = useState<{ installVersion?: string } | null>(null);
  const [toasts, setToasts] = useState<ToastItem[]>([]);
  const [tabContextMenu, setTabContextMenu] = useState<{ x: number; y: number; path: string } | null>(null);
  const [saveConflict, setSaveConflict] = useState<{
    path: string; title: string; vaultId?: string | null; disk: { html: string; version: string } | null;
  } | null>(null);
  const [resolvingSaveConflict, setResolvingSaveConflict] = useState(false);

  const activeTheme = useMemo(() => getThemeById(settings.themeId), [settings.themeId]);
  const activeTab = useMemo(
    () => openTabs.find((t) => t.path === activeTabPath) ?? null,
    [openTabs, activeTabPath]
  );

  // Refs 给防抖/WebSocket/快捷键使用，避免闭包陈旧值
  const openTabsRef = useRef(openTabs);
  const metadataDraftPaths = useRef<string[]>([]);
  const approvedUpdate = useRef<{ vaultId: string | null | undefined; discarded: OpenTab[] } | null>(null);
  const trackMetadataDrafts = useCallback((paths: string[]) => { metadataDraftPaths.current = paths; }, []);
  const setOpenTabs = useCallback((updater: OpenTab[] | ((tabs: OpenTab[]) => OpenTab[])) => {
    const next = typeof updater === 'function' ? updater(openTabsRef.current) : updater;
    openTabsRef.current = next;
    setOpenTabsState(next);
  }, []);
  const activeTabPathRef = useRef(activeTabPath);
  activeTabPathRef.current = activeTabPath;
  const settingsRef = useRef(settings);
  settingsRef.current = settings;
  const vaultRef = useRef(vault);
  vaultRef.current = vault;
  const openSeqRef = useRef(0);
  const refreshSeqRef = useRef(0);
  const vaultSwitchRef = useRef(false);
  const docOperationsRef = useRef(new Map<string, Promise<unknown>>());
  const mainRef = useRef<HTMLDivElement>(null);
  const workspaceRef = useRef<HTMLDivElement>(null);

  const updateVaultSnapshot = useCallback((snapshot: VaultSnapshot) => {
    if (snapshot.vaultId !== vaultRef.current.vaultId) return false;
    setVault(snapshot);
    return true;
  }, []);

  const enqueueDocumentOperation = useCallback(<T,>(path: string, operation: () => Promise<T>) => {
    const vaultId = vaultRef.current.vaultId;
    const key = `${vaultId}:${path}`;
    const pending = docOperationsRef.current;
    const run = (pending.get(key) ?? Promise.resolve()).catch(() => {}).then(() => {
      if (vaultId !== vaultRef.current.vaultId) throw new ApiError('收藏库已切换。', 409, 'vault-changed');
      return operation();
    });
    pending.set(key, run);
    const cleanup = () => { if (pending.get(key) === run) pending.delete(key); };
    void run.then(cleanup, cleanup);
    return run;
  }, []);

  useEffect(() => {
    const main = mainRef.current;
    if (!main) return;
    const observer = new ResizeObserver(([entry]) => setMainWidth(entry.contentRect.width));
    observer.observe(main);
    return () => observer.disconnect();
  }, [booting]);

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
    async (relativePath: string, fragment?: string) => {
      if (vaultSwitchRef.current) return;
      const seq = ++openSeqRef.current;
      const vaultId = vaultRef.current.vaultId;
      const existing = openTabsRef.current.find((t) => t.path === relativePath);
      if (existing) {
        if (fragment !== undefined)
          setOpenTabs((tabs) => tabs.map((tab) => tab.path === relativePath ? { ...tab, previewFragment: fragment } : tab));
        setActiveTabPath(existing.path);
        setSelectedNodePath(existing.path);
        return;
      }

      try {
        const data = await api.readFile(relativePath);
        if (seq !== openSeqRef.current || vaultId !== vaultRef.current.vaultId) return;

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
          version: data.version,
          previewFragment: fragment,
          previewRevision: Date.now(),
        };

        setOpenTabs((prev) => {
          if (prev.some((t) => t.path === newTab.path)) return prev;
          return [...prev, newTab];
        });
        setActiveTabPath(newTab.path);
        setSelectedNodePath(newTab.path);
        void api.getTree().then(updateVaultSnapshot).catch(() => {});
      } catch (e) {
        if (vaultId === vaultRef.current.vaultId) notify('error', '打开文件失败', (e as Error).message);
      }
    },
    [notify, setOpenTabs, updateVaultSnapshot]
  );

  const refreshVault = useCallback(async (reloadCleanTabs = false) => {
    if (!vaultRef.current.isOpen) return;
    const vaultId = vaultRef.current.vaultId;
    const request = ++refreshSeqRef.current;
    setContentRevision((v) => v + 1);
    try {
      const snap = await api.getTree();
      if (refreshSeqRef.current !== request || !updateVaultSnapshot(snap)) return;
      api
        .gitOverview()
        .then((overview) => { if (vaultId === vaultRef.current.vaultId) setGit(overview); })
        .catch(() => {});

      if (!reloadCleanTabs) return;
      const updates = await Promise.all(openTabsRef.current.map(async (tab) => {
        try {
          return { tab, fresh: await api.readFile(tab.path, false), missing: false };
        } catch (e) {
          return { tab, fresh: null, missing: e instanceof ApiError && e.status === 404 };
        }
      }));
      if (vaultId !== vaultRef.current.vaultId || refreshSeqRef.current !== request) return;
      const byPath = new Map(updates.map((entry) => [entry.tab.path, entry]));
      setOpenTabs((tabs) => tabs.map((tab) => {
        const entry = byPath.get(tab.path);
        if (!entry || tab.version !== entry.tab.version) return tab;
        if (entry.missing) return { ...tab, diskChanged: 'missing' };
        const fresh = entry.fresh;
        if (!fresh) return tab;
        if (fresh.version === tab.version) return tab.diskChanged ? { ...tab, diskChanged: undefined } : tab;
        if (tab.isDirty) return { ...tab, diskChanged: 'modified' };
        return {
          ...tab, version: fresh.version, content: fresh.html, savedContent: fresh.html,
          meta: fresh.meta, title: fresh.meta.title || tab.title,
          sizeBytes: fresh.sizeBytes, lastModified: fresh.lastModified,
          previewRevision: Date.now(), diskChanged: undefined,
        };
      }));
      setEditorExternalVersion((v) => v + 1);
    } catch {
      // ignore
    }
  }, [setOpenTabs, updateVaultSnapshot]);

  const describeSaveConflict = useCallback(async (tab: OpenTab, vaultId: string | null | undefined) => {
    let disk: { html: string; version: string } | null = null;
    try {
      disk = await api.readFile(tab.path, false);
    } catch (e) {
      if (!(e instanceof ApiError) || e.status !== 404) throw e;
    }
    if (vaultId === vaultRef.current.vaultId) setSaveConflict({ path: tab.path, title: tab.title, vaultId, disk });
  }, []);

  const applySavedDocument = useCallback((path: string, submitted: string, res: SavedDocument, metaOnly = false) => {
    let clean = false;
    setOpenTabs((tabs) => tabs.map((tab) => {
      if (tab.path !== path) return tab;
      const content = metaOnly
        ? (tab.isDirty ? replaceDocumentMetadata(tab.content, res.html) : res.html)
        : (tab.content === submitted ? res.html : tab.content);
      clean = content === res.html;
      return {
        ...tab, content, savedContent: res.html, isDirty: !clean, diskChanged: undefined,
        title: res.meta.title || tab.title, meta: res.meta, version: res.version,
        sizeBytes: res.sizeBytes, lastModified: res.lastModified, previewRevision: Date.now(),
      };
    }));
    setEditorExternalVersion((v) => v + 1);
    if (res.vault) updateVaultSnapshot(res.vault);
    return clean;
  }, [setOpenTabs, updateVaultSnapshot]);

  const saveTab = useCallback(
    async (tabPath?: string, overwriteVersion?: string): Promise<boolean> => {
      const targetPath = tabPath ?? activeTabPathRef.current;
      if (!targetPath) return false;
      try {
        return await enqueueDocumentOperation(targetPath, async () => {
          const tab = openTabsRef.current.find((t) => t.path === targetPath);
          if (!tab) return false;
          const vaultId = vaultRef.current.vaultId;
          try {
            const res = await api.saveFile({ path: tab.path, html: tab.content, expectedVersion: overwriteVersion ?? tab.version });
            if (vaultId !== vaultRef.current.vaultId) return false;
            const clean = applySavedDocument(tab.path, tab.content, res);
            if (clean) notify('success', `已保存 ${tab.title}`);
            else notify('info', '已保存写入的版本', '刚输入的内容仍保留为草稿。');
            void refreshVault(false);
            return clean;
          } catch (e) {
            if (e instanceof ApiError && e.code === 'document-changed' && vaultId === vaultRef.current.vaultId) {
              await describeSaveConflict(tab, vaultId);
              return false;
            }
            throw e;
          }
        });
      } catch (e) {
        notify('error', '保存失败', (e as Error).message);
        return false;
      }
    },
    [applySavedDocument, describeSaveConflict, enqueueDocumentOperation, notify, refreshVault]
  );

  // ═══════ 脏标签保护（关闭标签 / 切换 Vault / 退出应用） ═══════

  const guardDirtyAction = useCallback(
    (tabsToCheck: OpenTab[], title: string, proceed: (discarded?: OpenTab[]) => void | Promise<void>) => {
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
          if (dirty.some(({ path }) => openTabsRef.current.some((tab) => tab.path === path && tab.isDirty))) {
            notify('warning', '页面还有新的未保存修改');
            return;
          }
          await proceed();
        },
        onSecondary: async () => {
          await proceed(dirty);
        },
      });
    },
    [notify, saveTab]
  );

  const forceCloseTab = useCallback((path: string) => {
    void enqueueDocumentOperation(path, () => api.clearPreviewBuffer(path)).catch(() => {});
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
  }, [enqueueDocumentOperation, setOpenTabs]);

  const requestUpdateInstall = (installVersion: string) => {
    setUpdateDialog(null);
    const metadataDraft = openTabsRef.current.find((tab) => metadataDraftPaths.current.includes(tab.path));
    if (metadataDraft) {
      setActiveTabPath(metadataDraft.path);
      setMetaDrawerOpen(true);
      notify('warning', '请先保存页面属性，再继续升级', metadataDraft.title);
      return;
    }
    const vaultId = vaultRef.current.vaultId;
    guardDirtyAction(openTabsRef.current, '升级 WebForge 前保存修改？',
      (discarded = []) => {
        approvedUpdate.current = { vaultId, discarded };
        setUpdateDialog({ installVersion });
      });
  };

  const verifyUpdateCanClose = useCallback(() => {
    const approved = approvedUpdate.current;
    if (!approved || approved.vaultId !== vaultRef.current.vaultId || vaultSwitchRef.current)
      throw new Error('收藏库已切换，请重新检查更新。');
    const hasNewDraft = openTabsRef.current.some((tab) =>
      metadataDraftPaths.current.includes(tab.path) ||
      (tab.isDirty && !approved.discarded.some((entry) => entry.path === tab.path && entry.content === tab.content))
    );
    if (hasNewDraft)
      throw new Error('有新的未保存修改，请先保存后重新升级。');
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
      if (snap.vaultId === vaultRef.current.vaultId) return;
      vaultRef.current = snap;
      setApiVaultId(snap.vaultId);
      openSeqRef.current++;
      refreshSeqRef.current++;
      setOpenTabs([]);
      setActiveTabPath(null);
      setSelectedNodePath(null);
      setSelectedTag(null);
      setSearchScope(null);
      setSearchTextRequest(undefined);
      setMetaDrawerOpen(false);
      setSaveConflict(null);
      setVault(snap);
      setGit(gitOv);
      if (updatedSettings) setSettings(updatedSettings);
      notify('info', `已打开 Vault：${snap.vaultName}`, `${snap.fileCount} 个页面`);
    },
    [notify, setOpenTabs]
  );

  const pickVault = useCallback(() => {
    guardDirtyAction(openTabsRef.current, '切换 Vault 前保存修改？', async () => {
      if (vaultSwitchRef.current) return;
      vaultSwitchRef.current = true;
      setSwitchingVault(true);
      try {
        const res = await api.pickVault();
        if (!res.cancelled && res.vault) {
          applyOpenedVault(res.vault, res.git ?? null, res.settings);
        }
      } catch (e) {
        notify('error', '打开 Vault 失败', (e as Error).message);
      } finally {
        vaultSwitchRef.current = false;
        setSwitchingVault(false);
      }
    });
  }, [guardDirtyAction, applyOpenedVault, notify]);

  const openVaultByPath = useCallback(
    (path: string) => {
      guardDirtyAction(openTabsRef.current, '切换 Vault 前保存修改？', async () => {
        if (vaultSwitchRef.current) return;
        vaultSwitchRef.current = true;
        setSwitchingVault(true);
        try {
          const res = await api.openVault(path);
          applyOpenedVault(res.vault, res.git, res.settings);
        } catch (e) {
          notify('error', '打开 Vault 失败', (e as Error).message);
        } finally {
          vaultSwitchRef.current = false;
          setSwitchingVault(false);
        }
      });
    },
    [guardDirtyAction, applyOpenedVault, notify]
  );

  const reportImport = useCallback((result: ImportResult) => {
    const skipped = result.skipped.map((entry) => `${entry.fileName}（${entry.reason}）`);
    const details = [result.targetFolder || '收藏库根目录', ...skipped, ...result.warnings];
    notify(skipped.length || result.warnings.length ? 'warning' : 'success',
      result.imported.length ? `已导入 ${result.imported.length} 个 HTML 文件` : '没有导入文件',
      details.join(' · '));
    if (result.imported.length > 0) void refreshVault(false);
  }, [notify, refreshVault]);

  const pickImport = useCallback(async (targetFolder = '') => {
    try {
      const res = await api.pickImport(targetFolder);
      if (res.vault && !updateVaultSnapshot(res.vault)) return;
      if (!res.cancelled && res.result) {
        reportImport(res.result);
        requestAnimationFrame(() => { if (res.result?.imported[0]) void openFile(res.result.imported[0]); });
      }
    } catch (e) {
      notify('error', '导入 HTML 失败', (e as Error).message);
    }
  }, [notify, openFile, reportImport, updateVaultSnapshot]);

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
            if (msg.payload?.vaultId && msg.payload.vaultId !== vaultRef.current.vaultId) return;
            const vaultId = vaultRef.current.vaultId;
            const updateGit = (overview: GitOverview) => {
              if (vaultId === vaultRef.current.vaultId) setGit(overview);
            };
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
                const result = msg.payload as unknown as ImportResult | undefined;
                if (msg.payload?.error) notify('error', '导入 HTML 失败', String(msg.payload.error));
                if (result?.imported) reportImport(result);
                break;
              }
              case 'git:auto-committed':
                api.gitOverview().then(updateGit).catch(() => {});
                break;
              case 'git:auto-pulled': {
                const ok = Boolean(msg.payload?.success);
                const text = String(msg.payload?.message || '');
                api.gitOverview().then(updateGit).catch(() => {});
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
        setVersion(data.version);
        setSettings(data.settings);
        vaultRef.current = data.vault;
        setApiVaultId(data.vault.vaultId);
        setVault(data.vault);
        setGit(data.git);
        setBooting(false);
        connectWs();
      })
      .catch((err: Error) => {
        if (!disposed) {
          setBootError(err.message);
          setBooting(false);
          postNative({ type: 'app:startup-failed', message: err.message });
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
  }, [guardDirtyAction, notify, openFile, refreshVault, reportImport]);

  useEffect(() => {
    if (!booting && !bootError) postNative({ type: 'app:ready' });
  }, [booting, bootError]);

  // ═══════ 编辑器输入 → 220ms 防抖推送内存实时预览缓冲 ═══════

  const syncPreview = useCallback((path: string) => {
    const vaultId = vaultRef.current.vaultId;
    void enqueueDocumentOperation(path, async () => {
      const tab = openTabsRef.current.find((item) => item.path === path);
      if (!tab) return;
      let revision = Date.now();
      if (tab.isDirty)
        revision = (await api.updatePreviewBuffer(path, tab.content)).revision;
      else
        await api.clearPreviewBuffer(path);
      if (vaultId !== vaultRef.current.vaultId) return;
      setOpenTabs((tabs) => tabs.map((item) =>
        item.path === path && item.content === tab.content ? { ...item, previewRevision: revision } : item));
    }).catch(() => {});
  }, [enqueueDocumentOperation, setOpenTabs]);

  useEffect(() => {
    if (!activeTab?.path || settings.viewMode === 'source') return;
    const timer = window.setTimeout(() => syncPreview(activeTab.path), 220);
    return () => window.clearTimeout(timer);
  }, [activeTab?.path, activeTab?.content, activeTab?.isDirty, settings.viewMode, narrowSplitView, syncPreview]);

  const handleEditorChange = useCallback(
    (path: string, newContent: string) => {
      if (vaultSwitchRef.current) return;
      setOpenTabs((prev) =>
        prev.map((t) =>
          t.path === path
            ? { ...t, content: newContent, isDirty: newContent !== t.savedContent }
            : t
        )
      );

    },
    [setOpenTabs]
  );

  const setViewMode = useCallback(
    (mode: 'source' | 'split' | 'preview') => {
      updateSettings({ viewMode: mode });
    },
    [updateSettings]
  );

  // ═══════ 文件 CRUD 动作 ═══════

  const handleCreateFile = async (payload: { folder: string; fileName: string; title: string; templateId: string }) => {
    try {
      const res = await api.createFile(payload);
      if (!updateVaultSnapshot(res.vault)) return;
      setContentRevision((v) => v + 1);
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
      if (!updateVaultSnapshot(res.vault)) return;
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
      if (!updateVaultSnapshot(res.vault)) return;
      setContentRevision((v) => v + 1);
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
      if (!updateVaultSnapshot(res.vault)) return;
      setContentRevision((v) => v + 1);
      syncMovedPaths(res.fromPath, res.toPath);
      notify('success', `已移动至 ${targetFolder || 'Vault 根目录'}`);
    } catch (e) {
      notify('error', '移动失败', (e as Error).message);
    }
  };

  const handleDeleteNode = (node: VaultTreeNode) => {
    const vaultId = vaultRef.current.vaultId;
    setConfirmDialog({
      title: node.isDirectory ? `删除文件夹「${node.name}」？` : `删除页面「${node.name}」？`,
      message: node.isDirectory
        ? '该文件夹及其包含的所有子文件将被永久删除，此操作不可撤销。'
        : `确定要永久删除 ${node.relativePath} 吗？`,
      danger: true,
      primaryLabel: '确认删除',
      onPrimary: async () => {
        if (vaultId !== vaultRef.current.vaultId || vaultSwitchRef.current) return;
        try {
          const res = await api.deletePath(node.relativePath);
          if (!updateVaultSnapshot(res.vault)) return;
          setContentRevision((v) => v + 1);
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
      await enqueueDocumentOperation(path, async () => {
        const vaultId = vaultRef.current.vaultId;
        const tab = openTabsRef.current.find((item) => item.path === path);
        const res = await api.togglePin(path, tab?.version);
        if (vaultId !== vaultRef.current.vaultId) return;
        applySavedDocument(path, tab?.content ?? '', res, true);
        setContentRevision((v) => v + 1);
        notify('success', res.meta.pinned ? `已置顶 ${res.meta.title}` : `已取消置顶 ${res.meta.title}`);
      });
    } catch (e) {
      notify('error', '置顶操作失败', (e as Error).message);
      void refreshVault(true);
    }
  };

  const handleDuplicateFile = async (path: string) => {
    try {
      const res = await api.duplicateFile(path);
      if (!updateVaultSnapshot(res.vault)) return;
      setContentRevision((v) => v + 1);
      notify('success', `已创建副本：${res.path}`);
      await openFile(res.path);
    } catch (e) {
      notify('error', '创建副本失败', (e as Error).message);
    }
  };

  const handleSaveMeta = async (path: string, meta: HtmlDocumentMeta) => {
    try {
      return await enqueueDocumentOperation(path, async () => {
        const vaultId = vaultRef.current.vaultId;
        const tab = openTabsRef.current.find((item) => item.path === path);
        if (!tab) return false;
        const res = await api.updateMeta({ path, meta, expectedVersion: tab.version });
        if (vaultId !== vaultRef.current.vaultId) return false;
        applySavedDocument(path, tab.content, res, true);
        setContentRevision((v) => v + 1);
        notify('success', '页面属性与标签已保存');
        return true;
      });
    } catch (e) {
      notify('error', '保存属性失败', (e as Error).message);
      void refreshVault(true);
      return false;
    }
  };

  const handleScrapeSubmit = async (
    payload: { url: string; folder: string; title?: string; tags: string[] },
    signal?: AbortSignal,
  ) => {
    try {
      const res = await api.scrapeUrl(payload, signal);
      if (!updateVaultSnapshot(res.vault)) return;
      setContentRevision((v) => v + 1);
      const capture = res.capture;
      const detail = [`内联 ${res.inlinedStylesheets} 个样式表、${res.inlinedImages} 张图片`];
      if (capture && (capture.missingImages || capture.missingStylesheets || capture.remainingRemoteReferences))
        detail.push(`缺失 ${capture.missingStylesheets} 个样式表、${capture.missingImages} 张图片，${capture.remainingRemoteReferences} 个引用仍指向网络`);
      if (res.warning) detail.push(res.warning);
      notify(
        detail.length > 1 ? 'warning' : 'success',
        `已抓取：${res.title}`,
        detail.join(' · ')
      );
      await openFile(res.path);
    } catch (e) {
      if (!signal?.aborted) notify('error', '抓取网页失败', (e as Error).message);
      throw e;
    }
  };

  const saveConflictCopy = async () => {
    if (!saveConflict || resolvingSaveConflict || saveConflict.vaultId !== vaultRef.current.vaultId) return;
    const tab = openTabsRef.current.find((item) => item.path === saveConflict.path);
    if (!tab) return;
    setResolvingSaveConflict(true);
    try {
      const res = await api.saveCopy(tab.path, tab.content);
      if (saveConflict.vaultId !== vaultRef.current.vaultId) return;
      if (res.vault) updateVaultSnapshot(res.vault);
      setContentRevision((v) => v + 1);
      setSaveConflict(null);
      notify('success', '已另存草稿', res.path);
      await openFile(res.path);
    } catch (e) {
      notify('error', '另存草稿失败', (e as Error).message);
    } finally {
      setResolvingSaveConflict(false);
    }
  };

  const overwriteConflictedDocument = async () => {
    if (!saveConflict?.disk || resolvingSaveConflict || saveConflict.vaultId !== vaultRef.current.vaultId) return;
    setResolvingSaveConflict(true);
    try {
      if (await saveTab(saveConflict.path, saveConflict.disk.version)) setSaveConflict(null);
    } finally {
      setResolvingSaveConflict(false);
    }
  };

  const openSavedVersion = useCallback(async (path: string) => {
    const vaultId = vaultRef.current.vaultId;
    if (openTabsRef.current.some((tab) => tab.path === path && tab.isDirty)) {
      setConfirmDialog({
        title: '在浏览器打开已保存版本？',
        message: '这个页面还有未保存的修改。浏览器将打开磁盘上的已保存版本。',
        primaryLabel: '打开已保存版本',
        onPrimary: async () => {
          if (vaultId === vaultRef.current.vaultId) await api.openExternal(path);
        },
      });
      return;
    }
    try { await api.openExternal(path); }
    catch (e) { notify('error', '无法打开浏览器', (e as Error).message); }
  }, [notify]);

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
    const vaultId = vaultRef.current.vaultId;
    setIsSyncing(true);
    try {
      const res = await api.gitPull();
      if (vaultId !== vaultRef.current.vaultId) return;
      if (!updateVaultSnapshot(res.vault)) return;
      setGit(res.overview);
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
      if (vaultId === vaultRef.current.vaultId) notify('error', 'Pull 失败', (e as Error).message);
    } finally {
      setIsSyncing(false);
    }
  }, [notify, refreshVault, promptAllowTlsHost, updateVaultSnapshot]);

  const handleGitPush = useCallback(async () => {
    const vaultId = vaultRef.current.vaultId;
    setIsSyncing(true);
    try {
      const res = await api.gitPush();
      if (vaultId !== vaultRef.current.vaultId) return;
      setGit(res.overview);
      if (res.success) {
        notify('success', res.message);
        promptAllowTlsHost(res.insecureTlsSuggestion);
      } else {
        notify('error', 'Push 失败', res.message);
      }
    } catch (e) {
      if (vaultId === vaultRef.current.vaultId) notify('error', 'Push 失败', (e as Error).message);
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
          if (activeTabPathRef.current) void openSavedVersion(activeTabPathRef.current);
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
    [saveTab, pickVault, requestCloseTab, updateSettings, setViewMode, handleGitPull, handleGitPush, refreshVault, notify, openSavedVersion]
  );

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (vaultSwitchRef.current || updateDialog) return;
      const target = e.target as HTMLElement | null;
      const inInput = target && (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA' || target.isContentEditable);
      const treeFocused = target?.closest('[data-vault-tree]');

      if (e.key === 'F2' && treeFocused && !inInput && selectedNodePath) {
        e.preventDefault();
        setRenamingPath(selectedNodePath);
        return;
      }

      if (e.key === 'Delete' && treeFocused && !inInput && selectedNodePath) {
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
      if (combo !== 'ctrl+`' && target?.closest('[data-terminal-panel]')) return;
      if (combo === 'ctrl+s' && target?.closest('[data-metadata-editor]')) {
        e.preventDefault();
        target.closest('[data-metadata-editor]')?.querySelector<HTMLButtonElement>('[data-save-properties]')?.click();
        return;
      }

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
  }, [executeShortcut, selectedNodePath, updateDialog]);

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
      const ratio = Math.max(260 / rect.width, Math.min(1 - 300 / rect.width, (ev.clientX - rect.left) / rect.width));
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
        { id: 'act:editor-wrap', label: '编辑器：切换自动换行', category: 'action', run: () => updateSettings({ editorWordWrap: !settingsRef.current.editorWordWrap }) },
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

  const overlayProperties = mainWidth < 940;
  const centralWidth = mainWidth - (metaDrawerOpen && !overlayProperties ? 320 : 0);
  const compactSplit = settings.viewMode === 'split' && centralWidth < 620;
  const showEditor = settings.viewMode === 'source' || (settings.viewMode === 'split' && (!compactSplit || narrowSplitView === 'source'));
  const showPreview = settings.viewMode === 'preview' || (settings.viewMode === 'split' && (!compactSplit || narrowSplitView === 'preview'));
  const editorWidth = Math.max(260, Math.min(centralWidth - 305, centralWidth * splitRatio));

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
        onCheckUpdates={() => setUpdateDialog({})}
      />

      {/* ═══════════ 2. 主体工作区 ═══════════ */}
      <div className="flex min-h-0 flex-1 overflow-hidden">
        {/* 左侧可折叠、可拖拽调整宽度的侧边栏 */}
        {!settings.sidebarCollapsed && (
          <>
            <Sidebar
              contentRevision={contentRevision}
              searchTextRequest={searchTextRequest}
              onImport={pickImport}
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
              onOpenExternal={(p) => void openSavedVersion(p)}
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
        <div ref={mainRef} className="relative flex min-w-0 flex-1 flex-col overflow-hidden" aria-busy={switchingVault}>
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
                      role="tab"
                      aria-selected={active}
                      tabIndex={0}
                      onKeyDown={(e) => {
                        if (e.target !== e.currentTarget || (e.key !== 'Enter' && e.key !== ' ')) return;
                        e.preventDefault();
                        setActiveTabPath(tab.path);
                        setSelectedNodePath(tab.path);
                      }}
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

                  {compactSplit && (
                    <button
                      type="button"
                      onClick={() => setNarrowSplitView((current) => current === 'source' ? 'preview' : 'source')}
                      className="h-7 rounded-md px-2 hover:bg-[var(--wf-hover)]"
                      style={{ color: 'var(--wf-text-dim)' }}
                    >
                      {narrowSplitView === 'source' ? '查看预览' : '返回源码'}
                    </button>
                  )}

                  <button
                    type="button"
                    onClick={() => void saveTab(activeTab.path)}
                    title={activeTab.diskChanged ? '磁盘文件已变化，查看保存选项 (Ctrl+S)' : '保存 (Ctrl+S)'}
                    disabled={!activeTab.isDirty && !activeTab.diskChanged}
                    className="flex h-7 items-center gap-1 rounded-md px-2 text-[12px] font-medium transition-colors hover:opacity-90 disabled:opacity-70"
                    style={{
                      backgroundColor: activeTab.isDirty ? 'var(--wf-accent)' : 'transparent',
                      color: activeTab.isDirty ? 'var(--wf-accent-fg)' : 'var(--wf-text-dim)',
                    }}
                  >
                    <Save className="h-3.5 w-3.5" />
                    <span>保存</span>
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
                    style={{ display: showPreview ? 'none' : undefined, color: 'var(--wf-text-dim)' }}
                    onClick={() => void openSavedVersion(activeTab.path)}
                    title="在系统浏览器中打开已保存版本 (Ctrl+Shift+B)"
                    className="flex h-6 w-6 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
                  >
                    <ExternalLink className="h-3.5 w-3.5" />
                  </button>
                </div>
              )}
            </div>
          )}

          {/* 编辑/预览主容器 + 右侧属性抽屉 */}
          <div className="relative flex min-h-0 flex-1 overflow-hidden">
            {!activeTab ? (
              <WelcomeView
                vault={vault}
                recentVaults={settings.recentVaults}
                onPickVault={pickVault}
                onImport={pickImport}
                onOpenVault={openVaultByPath}
                onNewFile={() => setNewFileModal({ open: true, folder: '' })}
                onScrapeUrl={() => setScrapeModal({ open: true, folder: '' })}
                onOpenCommandPalette={() => setPaletteOpen(true)}
                onOpenFile={(p) => void openFile(p)}
              />
            ) : (
              <div ref={workspaceRef} className="flex min-h-0 min-w-0 flex-1 overflow-hidden">
                {/* Monaco 源码区 */}
                  <div
                    className="min-h-0 overflow-hidden"
                    style={{ display: showEditor ? undefined : 'none', width: showPreview ? editorWidth : '100%' }}
                  >
                    <MonacoCodeEditor
                      key={vault.vaultId ?? vault.vaultPath}
                      tabPath={activeTab.path}
                      content={activeTab.content}
                      externalVersion={editorExternalVersion}
                      openTabPaths={openTabs.map((t) => t.path)}
                      theme={activeTheme}
                      fontSize={settings.editorFontSize}
                      wordWrap={settings.editorWordWrap}
                      minimap={settings.editorMinimap && (!showPreview || editorWidth >= 360)}
                      visible={showEditor}
                      readOnly={switchingVault}
                      onChange={handleEditorChange}
                      onSaveShortcut={() => void saveTab()}
                      onCursorChange={(line, column) => setCursorPos({ line, column })}
                    />
                  </div>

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
                      fragment={activeTab.previewFragment}
                      revision={activeTab.previewRevision}
                      viewport={settings.previewViewport}
                      isDraggingSplitter={isDraggingSplit}
                      onViewportChange={(vp) => updateSettings({ previewViewport: vp })}
                      onReload={() => syncPreview(activeTab.path)}
                      onOpenExternal={() => void openSavedVersion(activeTab.path)}
                      onOpenVaultFile={(path, fragment) => void openFile(path, fragment)}
                      onOpenVaultExternal={(p) => void openSavedVersion(p)}
                      onForwardedShortcut={executeShortcut}
                    />
                  </div>
                )}
              </div>
            )}

            {/* 右侧页面属性与标签编辑面板 */}
            <MetadataDrawer
              key={vault.vaultId ?? vault.vaultPath}
              overlay={overlayProperties}
              visible={metaDrawerOpen}
              tab={activeTab}
              allTags={vault.tags}
              onSaveMeta={handleSaveMeta}
              onClose={() => setMetaDrawerOpen(false)}
              onDraftsChange={trackMetadataDrafts}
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
          {switchingVault && (
            <div role="status" className="absolute inset-0 z-40 grid place-items-center bg-black/30">
              <span className="rounded-lg px-4 py-2 text-sm" style={{ background: 'var(--wf-sidebar)' }}>正在打开收藏库…</span>
            </div>
          )}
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
            WebForge v{version}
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
        onSearchContent={(query) => {
          updateSettings({ sidebarCollapsed: false });
          setSearchScope(null);
          setSidebarTab('search');
          setSearchTextRequest({ query });
        }}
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
        key={vault.vaultId ?? vault.vaultPath}
        open={gitModal.open}
        initialTab={gitModal.tab}
        vault={vault}
        git={git}
        isSyncing={isSyncing}
        onClose={() => setGitModal((g) => ({ ...g, open: false }))}
        onGitUpdated={(ov, updatedVault) => {
          if (vault.vaultId !== vaultRef.current.vaultId) return;
          setGit(ov);
          if (updatedVault) updateVaultSnapshot(updatedVault);
        }}
        onOpenConflict={(path) => {
          setGitModal((current) => ({ ...current, open: false }));
          void openFile(path);
          setViewMode('source');
        }}
        onPull={handleGitPull}
        onPush={handleGitPush}
        onNotify={(kind, title, detail) => {
          if (vault.vaultId === vaultRef.current.vaultId) notify(kind, title, detail);
        }}
      />

      <ConfirmModal state={confirmDialog} onClose={() => setConfirmDialog(null)} />
      {updateDialog && (
        <UpdateDialog
          key={updateDialog.installVersion ?? 'check'}
          currentVersion={version}
          installVersion={updateDialog.installVersion}
          onClose={() => setUpdateDialog(null)}
          onInstall={requestUpdateInstall}
          onCheckAgain={() => setUpdateDialog({})}
          onBeforeApply={verifyUpdateCanClose}
        />
      )}
      {saveConflict && (
        <div className="fixed inset-0 z-[100] flex items-center justify-center bg-black/55 p-5">
          <section role="dialog" aria-modal="true" aria-labelledby="save-conflict-title"
            className="flex max-h-[85vh] w-full max-w-[900px] flex-col gap-4 overflow-auto rounded-xl border p-5"
            style={{ background: 'var(--wf-sidebar)', borderColor: 'var(--wf-border)' }}>
            <h2 id="save-conflict-title" className="text-base font-semibold">
              {saveConflict.disk ? '磁盘上的版本已更新' : '原文件已被删除或移动'}
            </h2>
            <p className="text-[13px]" style={{ color: 'var(--wf-text-dim)' }}>{saveConflict.title}</p>
            <div className={`grid gap-3 ${saveConflict.disk ? 'grid-cols-2' : 'grid-cols-1'}`}>
              {saveConflict.disk && (
                <div className="min-w-0">
                  <h3 className="mb-1 text-[12px] font-semibold">磁盘上的版本</h3>
                  <pre tabIndex={0} className="max-h-[50vh] overflow-auto whitespace-pre-wrap break-words rounded border p-2 text-xs">
                    {saveConflict.disk.html}
                  </pre>
                </div>
              )}
              <div className="min-w-0">
                <h3 className="mb-1 text-[12px] font-semibold">当前草稿</h3>
                <pre tabIndex={0} className="max-h-[50vh] overflow-auto whitespace-pre-wrap break-words rounded border p-2 text-xs">
                  {openTabs.find((tab) => tab.path === saveConflict.path)?.content}
                </pre>
              </div>
            </div>
            <div className="flex flex-wrap justify-end gap-2 text-[13px]">
              <button type="button" disabled={resolvingSaveConflict} className="rounded px-3 py-1.5 hover:bg-[var(--wf-hover)]"
                onClick={() => setSaveConflict(null)}>继续编辑</button>
              {saveConflict.disk && (
                <button type="button" disabled={resolvingSaveConflict} className="rounded border px-3 py-1.5"
                  onClick={() => void overwriteConflictedDocument()}>覆盖磁盘版本</button>
              )}
              <button type="button" disabled={resolvingSaveConflict} className="rounded px-3 py-1.5 font-medium"
                style={{ background: 'var(--wf-accent)', color: 'var(--wf-accent-fg)' }}
                onClick={() => void saveConflictCopy()}>另存草稿</button>
            </div>
          </section>
        </div>
      )}
      <ToastStack toasts={toasts} onDismiss={(id) => setToasts((prev) => prev.filter((t) => t.id !== id))} />
    </div>
  );
};
