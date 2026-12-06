import React, { Suspense, lazy, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  ChevronDown,
  Code2,
  Columns2,
  Copy,
  ExternalLink,
  Eye,
  FileCode2,
  Globe,
  Info,
  Pin,
  Radio,
  Save,
  Search,
  Upload,
  Wand2,
  X,
} from 'lucide-react';
import { api, ApiError, getBootConfig, postNative, postNativeDropFiles, setApiVaultId } from './api';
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
import { PreviewPane } from './components/PreviewPane';
import { MetadataDrawer } from './components/MetadataDrawer';
import { WelcomeView } from './components/WelcomeView';

// 启动零开销：Monaco (3.3MB)、xterm 终端与低频弹窗全部按需懒加载
const MonacoCodeEditor = lazy(() =>
  import('./components/MonacoCodeEditor').then((m) => ({ default: m.MonacoCodeEditor }))
);
const TerminalDrawer = lazy(() =>
  import('./components/TerminalDrawer').then((m) => ({ default: m.TerminalDrawer }))
);
const GitModal = lazy(() =>
  import('./components/GitModal').then((m) => ({ default: m.GitModal }))
);
const UpdateDialog = lazy(() =>
  import('./components/UpdateDialog').then((m) => ({ default: m.UpdateDialog }))
);
const SettingsModal = lazy(() =>
  import('./components/SettingsModal').then((m) => ({ default: m.SettingsModal }))
);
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
  splitRatio: 0.5,
  sidebarSort: 'name',
  previewZoom: 100,
};

function getSessionKey(vaultPath?: string | null) {
  return vaultPath ? `wf_workspace_session:${vaultPath.toLowerCase()}` : null;
}

function loadSavedSession(vaultPath?: string | null): { tabs: string[]; active: string | null } | null {
  const key = getSessionKey(vaultPath);
  if (!key) return null;
  try {
    const raw = localStorage.getItem(key);
    if (!raw) return null;
    const parsed = JSON.parse(raw) as { tabs?: unknown; active?: unknown };
    if (!Array.isArray(parsed.tabs)) return null;
    return {
      tabs: parsed.tabs.filter((p): p is string => typeof p === 'string').slice(0, 12),
      active: typeof parsed.active === 'string' ? parsed.active : null,
    };
  } catch {
    return null;
  }
}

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
  const [terminalMounted, setTerminalMounted] = useState(false);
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
  const [settingsModal, setSettingsModal] = useState<{ open: boolean; tab: 'preferences' | 'shortcuts' }>({
    open: false,
    tab: 'preferences',
  });
  const [toasts, setToasts] = useState<ToastItem[]>([]);
  const [tabContextMenu, setTabContextMenu] = useState<{ x: number; y: number; path: string } | null>(null);
  const [tabsMenuOpen, setTabsMenuOpen] = useState(false);
  const [draggingTabPath, setDraggingTabPath] = useState<string | null>(null);
  const [tabDropTarget, setTabDropTarget] = useState<string | null>(null);
  const [findRequest, setFindRequest] = useState<{ query: string; nonce: number } | null>(null);
  const [formatTick, setFormatTick] = useState(0);
  const [windowFileDragOver, setWindowFileDragOver] = useState(false);
  const [saveConflict, setSaveConflict] = useState<{
    path: string; title: string; vaultId?: string | null; disk: { html: string; version: string } | null;
  } | null>(null);
  const [resolvingSaveConflict, setResolvingSaveConflict] = useState(false);

  const activeTheme = useMemo(() => getThemeById(settings.themeId), [settings.themeId]);
  const activeTab = useMemo(
    () => openTabs.find((t) => t.path === activeTabPath) ?? null,
    [openTabs, activeTabPath]
  );
  const duplicateTabTitles = useMemo(() => {
    const counts = new Map<string, number>();
    for (const t of openTabs) counts.set(t.title, (counts.get(t.title) ?? 0) + 1);
    return counts;
  }, [openTabs]);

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
  const sessionReadyVaultRef = useRef<string | null>(null);
  const closedTabsRef = useRef<string[]>([]);
  const activeFolderRef = useRef<string>('');
  const docOperationsRef = useRef(new Map<string, Promise<unknown>>());
  const mainRef = useRef<HTMLDivElement>(null);
  const workspaceRef = useRef<HTMLDivElement>(null);
  const tabsMenuRef = useRef<HTMLDivElement>(null);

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

  useEffect(() => {
    if (terminalOpen && !terminalMounted) setTerminalMounted(true);
  }, [terminalOpen, terminalMounted]);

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
    async (relativePath: string, fragment?: string, highlightQuery?: string) => {
      if (vaultSwitchRef.current) return;
      const seq = ++openSeqRef.current;
      const vaultId = vaultRef.current.vaultId;
      const existing = openTabsRef.current.find((t) => t.path === relativePath);
      if (existing) {
        if (fragment !== undefined || highlightQuery !== undefined) {
          setOpenTabs((tabs) =>
            tabs.map((tab) =>
              tab.path === relativePath
                ? {
                    ...tab,
                    previewFragment: fragment !== undefined ? fragment : tab.previewFragment,
                    highlightQuery: highlightQuery !== undefined ? highlightQuery : tab.highlightQuery,
                  }
                : tab
            )
          );
        }
        setActiveTabPath(existing.path);
        setSelectedNodePath(existing.path);
        if (highlightQuery?.trim()) {
          setFindRequest({ query: highlightQuery.trim(), nonce: Date.now() });
        }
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
          highlightQuery: highlightQuery?.trim() || undefined,
        };

        setOpenTabs((prev) => {
          if (prev.some((t) => t.path === newTab.path)) return prev;
          return [...prev, newTab];
        });
        setActiveTabPath(newTab.path);
        setSelectedNodePath(newTab.path);
        if (highlightQuery?.trim()) {
          setFindRequest({ query: highlightQuery.trim(), nonce: Date.now() });
        }
        void api.getTree().then(updateVaultSnapshot).catch(() => {});
      } catch (e) {
        if (vaultId === vaultRef.current.vaultId) notify('error', '打开文件失败', (e as Error).message);
      }
    },
    [notify, setOpenTabs, updateVaultSnapshot]
  );

  // 恢复上次关闭前该 Vault 的标签页会话（仅立即可视的活跃页读盘，其余标签按需懒加载，避免启动突增 I/O）
  const restoreVaultSession = useCallback(
    async (snap: VaultSnapshot) => {
      sessionReadyVaultRef.current = null;
      if (!snap.isOpen || !snap.vaultPath) return;
      const saved = loadSavedSession(snap.vaultPath);
      if (!saved || saved.tabs.length === 0) {
        sessionReadyVaultRef.current = snap.vaultPath;
        return;
      }
      const byPath = new Map(snap.files.map((f) => [f.relativePath, f]));
      const toRestore = saved.tabs.filter((p) => byPath.has(p));
      if (toRestore.length === 0) {
        sessionReadyVaultRef.current = snap.vaultPath;
        return;
      }
      const nextActive =
        saved.active && toRestore.includes(saved.active)
          ? saved.active
          : toRestore[0];
      const now = Date.now();
      const restoredTabs: OpenTab[] = toRestore.map((p) => {
        const info = byPath.get(p)!;
        return {
          path: info.relativePath,
          fileName: info.fileName,
          title: info.title || info.fileName.replace(/\.html?$/i, ''),
          content: '',
          savedContent: '',
          meta: {
            id: '',
            title: info.title || info.fileName.replace(/\.html?$/i, ''),
            sourceUrl: info.sourceUrl,
            tags: info.tags,
            created: info.lastModified,
            modified: info.lastModified,
            pinned: info.pinned,
            description: info.description,
          },
          isDirty: false,
          sizeBytes: info.sizeBytes,
          lastModified: info.lastModified,
          version: '',
          previewRevision: now,
          contentLoaded: false,
        };
      });
      setOpenTabs(restoredTabs);
      setActiveTabPath(nextActive);
      setSelectedNodePath(nextActive);
      sessionReadyVaultRef.current = snap.vaultPath;
    },
    [setOpenTabs]
  );

  // 按需补齐尚未读入全文的活跃标签（编辑、属性修改、保存冲突校验所需）
  useEffect(() => {
    if (!activeTab || activeTab.contentLoaded !== false) return;
    const targetPath = activeTab.path;
    const vaultId = vaultRef.current.vaultId;
    let cancelled = false;
    api
      .readFile(targetPath, false)
      .then((data) => {
        if (cancelled || vaultId !== vaultRef.current.vaultId) return;
        setOpenTabs((tabs) =>
          tabs.map((t) =>
            t.path === targetPath && t.contentLoaded === false
              ? {
                  ...t,
                  content: data.html,
                  savedContent: data.html,
                  meta: data.meta,
                  title: data.meta.title || t.title,
                  sizeBytes: data.sizeBytes,
                  lastModified: data.lastModified,
                  version: data.version,
                  contentLoaded: true,
                }
              : t
          )
        );
        setEditorExternalVersion((v) => v + 1);
      })
      .catch(() => {});
    return () => {
      cancelled = true;
    };
  }, [activeTab?.path, activeTab?.contentLoaded, setOpenTabs]);

  // 持久化当前 Vault 打开的标签页与活跃页
  useEffect(() => {
    if (!vault.isOpen || !vault.vaultPath || sessionReadyVaultRef.current !== vault.vaultPath) return;
    const key = getSessionKey(vault.vaultPath);
    if (!key) return;
    try {
      localStorage.setItem(
        key,
        JSON.stringify({ tabs: openTabs.map((t) => t.path), active: activeTabPath })
      );
    } catch {
      // ignore
    }
  }, [openTabs, activeTabPath, vault.isOpen, vault.vaultPath]);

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
      const loadedTabs = openTabsRef.current.filter((t) => t.contentLoaded !== false);
      const updates = await Promise.all(loadedTabs.map(async (tab) => {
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
    closedTabsRef.current = [path, ...closedTabsRef.current.filter((p) => p !== path)].slice(0, 20);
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

  const reopenLastClosedTab = useCallback(() => {
    while (closedTabsRef.current.length > 0) {
      const candidate = closedTabsRef.current.shift()!;
      const existsInVault = vaultRef.current.files.some((f) => f.relativePath === candidate);
      if (existsInVault && !openTabsRef.current.some((t) => t.path === candidate)) {
        void openFile(candidate);
        return;
      }
    }
  }, [openFile]);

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
      closedTabsRef.current = [];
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
      if (updatedSettings) {
        setSettings(updatedSettings);
        if (typeof updatedSettings.splitRatio === 'number') setSplitRatio(updatedSettings.splitRatio);
      }
      notify('info', `已打开收藏库：${snap.vaultName}`, `${snap.fileCount} 篇网页`);
      void restoreVaultSession(snap);
    },
    [notify, restoreVaultSession, setOpenTabs]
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
        if (typeof data.settings.splitRatio === 'number') {
          setSplitRatio(data.settings.splitRatio);
        }
        vaultRef.current = data.vault;
        setApiVaultId(data.vault.vaultId);
        setVault(data.vault);
        setGit(data.git);
        setBooting(false);
        connectWs();
        void restoreVaultSession(data.vault);
        // Git 状态异步加载，绝不阻塞冷启动首帧渲染
        if (data.vault.isOpen && !data.git) {
          const bootVaultId = data.vault.vaultId;
          api
            .gitOverview()
            .then((overview) => {
              if (!disposed && bootVaultId === vaultRef.current.vaultId) setGit(overview);
            })
            .catch(() => {});
        }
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

  const handleSaveMeta = async (path: string, meta: HtmlDocumentMeta, silent = false) => {
    try {
      return await enqueueDocumentOperation(path, async () => {
        const vaultId = vaultRef.current.vaultId;
        const tab = openTabsRef.current.find((item) => item.path === path);
        if (!tab) return false;
        const res = await api.updateMeta({ path, meta, expectedVersion: tab.version });
        if (vaultId !== vaultRef.current.vaultId) return false;
        applySavedDocument(path, tab.content, res, true);
        setContentRevision((v) => v + 1);
        if (!silent) notify('success', '页面属性与标签已保存');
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
        case 'ctrl+f':
          if (activeTabPathRef.current && settingsRef.current.viewMode !== 'source') {
            setFindRequest({ query: '', nonce: Date.now() });
          }
          break;
        case 'ctrl+o':
          pickVault();
          break;
        case 'ctrl+n':
          if (vaultRef.current.isOpen) setNewFileModal({ open: true, folder: activeFolderRef.current });
          break;
        case 'ctrl+w':
          if (activeTabPathRef.current) requestCloseTab(activeTabPathRef.current);
          break;
        case 'ctrl+shift+t':
          reopenLastClosedTab();
          break;
        case 'ctrl+tab':
        case 'ctrl+shift+tab': {
          const tabs = openTabsRef.current;
          if (tabs.length < 2) break;
          const idx = tabs.findIndex((t) => t.path === activeTabPathRef.current);
          const step = combo === 'ctrl+shift+tab' ? -1 : 1;
          const next = tabs[(Math.max(0, idx) + step + tabs.length) % tabs.length];
          if (next) {
            setActiveTabPath(next.path);
            setSelectedNodePath(next.path);
          }
          break;
        }
        case 'ctrl+=':
        case 'ctrl++':
          if (settingsRef.current.viewMode === 'source') {
            updateSettings({ editorFontSize: Math.min(24, settingsRef.current.editorFontSize + 1) });
          } else {
            updateSettings({ previewZoom: Math.min(200, (settingsRef.current.previewZoom ?? 100) + 10) });
          }
          break;
        case 'ctrl+-':
          if (settingsRef.current.viewMode === 'source') {
            updateSettings({ editorFontSize: Math.max(11, settingsRef.current.editorFontSize - 1) });
          } else {
            updateSettings({ previewZoom: Math.max(50, (settingsRef.current.previewZoom ?? 100) - 10) });
          }
          break;
        case 'ctrl+0':
          if (settingsRef.current.viewMode === 'source') {
            updateSettings({ editorFontSize: 14 });
          } else {
            updateSettings({ previewZoom: 100 });
          }
          break;
        case 'ctrl+,':
          setSettingsModal({ open: true, tab: 'preferences' });
          break;
        case 'ctrl+/':
          setSettingsModal({ open: true, tab: 'shortcuts' });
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
          notify('info', '已刷新收藏库文件树');
          break;
      }
    },
    [saveTab, pickVault, requestCloseTab, reopenLastClosedTab, updateSettings, setViewMode, handleGitPull, handleGitPush, refreshVault, notify, openSavedVersion]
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
        'ctrl+tab',
        'ctrl+shift+tab',
        'ctrl+shift+t',
        'ctrl+=',
        'ctrl++',
        'ctrl+-',
        'ctrl+0',
        'ctrl+,',
        'ctrl+/',
        'ctrl+shift+f',
        'ctrl+shift+b',
        'ctrl+shift+c',
        'ctrl+shift+h',
        'ctrl+shift+l',
        'ctrl+shift+p',
      ];
      if (combo === 'ctrl+f' && !inInput && settingsRef.current.viewMode !== 'source' && activeTabPathRef.current) {
        e.preventDefault();
        executeShortcut(combo);
        return;
      }
      if (handled.includes(combo)) {
        e.preventDefault();
        executeShortcut(combo);
      }
    };

    window.addEventListener('keydown', onKeyDown, true);
    return () => window.removeEventListener('keydown', onKeyDown, true);
  }, [executeShortcut, selectedNodePath, updateDialog]);

  // 关闭标签页右键菜单 / 全部标签下拉
  useEffect(() => {
    if (!tabContextMenu && !tabsMenuOpen) return;
    const close = (e: MouseEvent) => {
      if (tabContextMenu) setTabContextMenu(null);
      if (tabsMenuOpen && tabsMenuRef.current && !tabsMenuRef.current.contains(e.target as Node)) {
        setTabsMenuOpen(false);
      }
    };
    const onEsc = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        setTabContextMenu(null);
        setTabsMenuOpen(false);
      }
    };
    window.addEventListener('mousedown', close);
    window.addEventListener('keydown', onEsc);
    return () => {
      window.removeEventListener('mousedown', close);
      window.removeEventListener('keydown', onEsc);
    };
  }, [tabContextMenu, tabsMenuOpen]);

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
    let latestRatio = splitRatio;
    const onMove = (ev: MouseEvent) => {
      latestRatio = Math.max(260 / rect.width, Math.min(1 - 300 / rect.width, (ev.clientX - rect.left) / rect.width));
      setSplitRatio(latestRatio);
    };
    const onUp = () => {
      setIsDraggingSplit(false);
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
      api.patchSettings({ splitRatio: Number(latestRatio.toFixed(4)) }).catch(() => {});
    };
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
  };

  // ═══════ 命令面板动作表 ═══════

  const paletteActions = useMemo<PaletteCommand[]>(() => {
    const list: PaletteCommand[] = [
      { id: 'act:open-vault', label: '打开或切换本地收藏库', shortcut: 'Ctrl+O', category: 'action', run: pickVault },
      { id: 'act:settings', label: '打开偏好设置', shortcut: 'Ctrl+,', category: 'action', run: () => setSettingsModal({ open: true, tab: 'preferences' }) },
      { id: 'act:shortcuts', label: '查看快捷键速查表', shortcut: 'Ctrl+/', category: 'action', run: () => setSettingsModal({ open: true, tab: 'shortcuts' }) },
      { id: 'act:check-update', label: '检查 WebForge 软件更新', category: 'action', run: () => setUpdateDialog({}) },
      { id: 'act:toggle-sidebar', label: '展开 / 收起左侧边栏', shortcut: 'Ctrl+B', category: 'action', run: () => updateSettings({ sidebarCollapsed: !settings.sidebarCollapsed }) },
      { id: 'act:toggle-term', label: '打开 / 收起集成终端 (ConPTY)', shortcut: 'Ctrl+`', category: 'action', run: () => setTerminalOpen((v) => !v) },
    ];
    if (vault.isOpen) {
      list.push(
        { id: 'act:scrape', label: '从网页 URL 抓取并离线收藏', category: 'action', run: () => setScrapeModal({ open: true, folder: activeFolderRef.current }) },
        { id: 'act:import', label: '导入本地 HTML 文件', category: 'action', run: () => void pickImport(activeFolderRef.current) },
        { id: 'act:search', label: '全文内容搜索', shortcut: 'Ctrl+Shift+F', category: 'action', run: () => { updateSettings({ sidebarCollapsed: false }); setSidebarTab('search'); } },
        { id: 'act:sort', label: `文件树排序：切换为${(settings.sidebarSort ?? 'name') === 'name' ? '按最近修改' : '按名称'}`, category: 'action', run: () => updateSettings({ sidebarSort: (settingsRef.current.sidebarSort ?? 'name') === 'name' ? 'modified' : 'name' }) },
        { id: 'act:reopen-tab', label: '恢复最近关闭的标签页', shortcut: 'Ctrl+Shift+T', category: 'action', run: reopenLastClosedTab },
        { id: 'act:new-file', label: '新建空白 HTML 页面', shortcut: 'Ctrl+N', category: 'action', run: () => setNewFileModal({ open: true, folder: activeFolderRef.current }) },
        { id: 'act:new-folder', label: '新建分类文件夹', category: 'action', run: () => setNewFolderModal({ open: true, parent: activeFolderRef.current }) },
        { id: 'act:mode-preview', label: '视图模式：沉浸预览', shortcut: 'Ctrl+3', category: 'action', run: () => setViewMode('preview') },
        { id: 'act:mode-split', label: '视图模式：源码 + 实时预览分屏', shortcut: 'Ctrl+2', category: 'action', run: () => setViewMode('split') },
        { id: 'act:mode-source', label: '视图模式：纯源码', shortcut: 'Ctrl+1', category: 'action', run: () => setViewMode('source') },
        { id: 'act:git-changes', label: 'Git：查看变更与提交', shortcut: 'Ctrl+Shift+C', category: 'action', run: () => setGitModal({ open: true, tab: 'changes' }) },
        { id: 'act:git-history', label: 'Git：查看提交历史与 Diff', shortcut: 'Ctrl+Shift+H', category: 'action', run: () => setGitModal({ open: true, tab: 'history' }) },
        { id: 'act:git-config', label: 'Git：配置远程仓库与 Token', category: 'action', run: () => setGitModal({ open: true, tab: 'config' }) },
        { id: 'act:git-pull', label: 'Git：Pull 拉取远程更新', shortcut: 'Ctrl+Shift+L', category: 'action', run: () => void handleGitPull() },
        { id: 'act:git-push', label: 'Git：Push 推送到远程', shortcut: 'Ctrl+Shift+P', category: 'action', run: () => void handleGitPush() },
        { id: 'act:refresh', label: '刷新收藏库文件树', shortcut: 'F5', category: 'action', run: () => void refreshVault(true) }
      );
    }
    if (activeTab) {
      list.push(
        { id: 'act:find-in-page', label: '在当前网页中查找', shortcut: 'Ctrl+F', category: 'action', run: () => setFindRequest({ query: '', nonce: Date.now() }) },
        { id: 'act:meta', label: '整理当前页面标题、文件夹与标签', category: 'action', run: () => setMetaDrawerOpen((v) => !v) },
        { id: 'act:pin', label: activeTab.meta.pinned ? '取消置顶当前页面' : '置顶当前页面', category: 'action', run: () => void handleTogglePin(activeTab.path) },
        { id: 'act:browser', label: '在系统默认浏览器中打开当前页面', shortcut: 'Ctrl+Shift+B', category: 'action', run: () => void openSavedVersion(activeTab.path) },
        { id: 'act:format-html', label: '源码编辑器：格式化 HTML', category: 'action', run: () => setFormatTick((v) => v + 1) },
        { id: 'act:editor-wrap', label: '源码编辑器：切换自动换行', category: 'action', run: () => updateSettings({ editorWordWrap: !settingsRef.current.editorWordWrap }) },
        { id: 'act:editor-minimap', label: '源码编辑器：切换右侧缩略图 (Minimap)', category: 'action', run: () => updateSettings({ editorMinimap: !settingsRef.current.editorMinimap }) },
        { id: 'act:save', label: `保存当前页面 (${activeTab.title})`, shortcut: 'Ctrl+S', category: 'action', run: () => void saveTab() }
      );
    }
    return list;
  }, [vault.isOpen, activeTab, settings.sidebarCollapsed, settings.sidebarSort, pickVault, pickImport, reopenLastClosedTab, updateSettings, setViewMode, handleGitPull, handleGitPush, refreshVault, saveTab, openSavedVersion]);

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
  const centralWidth = mainWidth - (metaDrawerOpen && !overlayProperties ? 312 : 0);
  const compactSplit = settings.viewMode === 'split' && centralWidth < 620;
  const showEditor = settings.viewMode === 'source' || (settings.viewMode === 'split' && (!compactSplit || narrowSplitView === 'source'));
  const showPreview = settings.viewMode === 'preview' || (settings.viewMode === 'split' && (!compactSplit || narrowSplitView === 'preview'));
  const editorWidth = Math.max(260, Math.min(centralWidth - 305, centralWidth * splitRatio));
  const previewZoom = settings.previewZoom ?? 100;
  const activeSourceUrl = activeTab?.meta.sourceUrl && /^https?:\/\//i.test(activeTab.meta.sourceUrl)
    ? activeTab.meta.sourceUrl
    : null;

  const reorderTabs = (fromPath: string, toPath: string) => {
    if (fromPath === toPath) return;
    setOpenTabs((prev) => {
      const fromIdx = prev.findIndex((t) => t.path === fromPath);
      const toIdx = prev.findIndex((t) => t.path === toPath);
      if (fromIdx < 0 || toIdx < 0) return prev;
      const next = [...prev];
      const [moved] = next.splice(fromIdx, 1);
      next.splice(toIdx, 0, moved);
      return next;
    });
  };

  return (
    <div
      className="relative flex h-full w-full flex-col overflow-hidden"
      style={{ backgroundColor: 'var(--wf-bg)', color: 'var(--wf-text)' }}
      onDragOver={(e) => {
        if (!vault.isOpen || draggingTabPath) return;
        if (e.dataTransfer.types.includes('Files')) {
          e.preventDefault();
          e.dataTransfer.dropEffect = 'copy';
          setWindowFileDragOver(true);
        }
      }}
      onDragLeave={(e) => {
        if (!e.currentTarget.contains(e.relatedTarget as Node)) {
          setWindowFileDragOver(false);
        }
      }}
      onDrop={(e) => {
        setWindowFileDragOver(false);
        if (!vault.isOpen || draggingTabPath) return;
        if (e.dataTransfer.files && e.dataTransfer.files.length > 0) {
          e.preventDefault();
          postNativeDropFiles(Array.from(e.dataTransfer.files), activeFolderRef.current);
        }
      }}
    >
      {ResizeEdges}

      {/* 全窗口拖拽导入提示 */}
      {windowFileDragOver && (
        <div
          className="pointer-events-none fixed inset-3 z-50 flex flex-col items-center justify-center rounded-2xl border-2 border-dashed backdrop-blur-xs"
          style={{
            borderColor: 'var(--wf-accent)',
            backgroundColor: 'color-mix(in srgb, var(--wf-bg) 82%, transparent)',
          }}
        >
          <Upload className="mb-2 h-8 w-8" style={{ color: 'var(--wf-accent)' }} />
          <div className="text-[15px] font-semibold">松开以导入 HTML 网页</div>
          <div className="mt-1 text-[12px]" style={{ color: 'var(--wf-text-dim)' }}>
            将归档至：{activeFolderRef.current || '收藏库根目录'}
          </div>
        </div>
      )}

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
        onOpenSettings={() => setSettingsModal({ open: true, tab: 'preferences' })}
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
              sortBy={settings.sidebarSort ?? 'name'}
              activeFilePath={activeTabPath}
              selectedNodePath={selectedNodePath}
              selectedTag={selectedTag}
              searchScope={searchScope}
              onTabChange={setSidebarTab}
              onSortChange={(sidebarSort) => updateSettings({ sidebarSort })}
              onSelectNode={(n) => setSelectedNodePath(n.relativePath)}
              onOpenFile={(p, q) => void openFile(p, undefined, q)}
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
              onActiveFolderChange={(folder) => { activeFolderRef.current = folder; }}
            />
            <div
              onMouseDown={startSidebarResize}
              className="w-[4px] shrink-0 cursor-col-resize bg-transparent transition-colors hover:bg-[var(--wf-accent)]"
            />
          </>
        )}

        {/* 中间：标签栏 + 编辑器/预览分屏 + 属性侧栏 + 底部真实终端 */}
        <div ref={mainRef} className="relative flex min-w-0 flex-1 flex-col overflow-hidden" aria-busy={switchingVault}>
          {/* 标签栏 + 阅读/整理优先文档控制条 */}
          {openTabs.length > 0 && (
            <div
              className="flex h-[36px] shrink-0 items-center justify-between border-b pr-2"
              style={{ backgroundColor: 'var(--wf-sidebar)', borderColor: 'var(--wf-border)' }}
            >
              {/* 可拖拽排序、横向滚轮滚动的现代标签栏 */}
              <div className="flex h-full min-w-0 flex-1 items-center">
                <div
                  className="wf-no-scrollbar flex h-full min-w-0 flex-1 items-end overflow-x-auto"
                  onWheel={(e) => {
                    if (Math.abs(e.deltaY) > 0) {
                      e.currentTarget.scrollLeft += e.deltaY;
                    }
                  }}
                >
                  {openTabs.map((tab) => {
                    const active = tab.path === activeTabPath;
                    const isDup = (duplicateTabTitles.get(tab.title) ?? 0) > 1;
                    const parentHint = isDup && tab.path.includes('/')
                      ? tab.path.slice(0, tab.path.lastIndexOf('/')).split('/').pop()
                      : null;
                    const isDropTarget = tabDropTarget === tab.path && draggingTabPath !== tab.path;

                    return (
                      <div
                        key={tab.path}
                        draggable
                        onDragStart={(e) => {
                          setDraggingTabPath(tab.path);
                          e.dataTransfer.effectAllowed = 'move';
                          e.dataTransfer.setData('text/webforge-tab', tab.path);
                        }}
                        onDragOver={(e) => {
                          if (!draggingTabPath || draggingTabPath === tab.path) return;
                          e.preventDefault();
                          setTabDropTarget(tab.path);
                        }}
                        onDragLeave={() => {
                          if (tabDropTarget === tab.path) setTabDropTarget(null);
                        }}
                        onDrop={(e) => {
                          if (!draggingTabPath) return;
                          e.preventDefault();
                          reorderTabs(draggingTabPath, tab.path);
                          setDraggingTabPath(null);
                          setTabDropTarget(null);
                        }}
                        onDragEnd={() => {
                          setDraggingTabPath(null);
                          setTabDropTarget(null);
                        }}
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
                        className="group relative flex h-full max-w-[210px] min-w-[96px] shrink-0 cursor-pointer items-center gap-1.5 border-r px-2.5 transition-colors"
                        style={{
                          borderColor: 'var(--wf-border)',
                          backgroundColor: active ? 'var(--wf-bg)' : 'transparent',
                          color: active ? 'var(--wf-text)' : 'var(--wf-text-dim)',
                          boxShadow: isDropTarget ? 'inset 2px 0 0 var(--wf-accent)' : undefined,
                        }}
                      >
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
                          {parentHint && (
                            <span className="ml-1 text-[11px] font-normal" style={{ color: 'var(--wf-text-muted)' }}>
                              · {parentHint}
                            </span>
                          )}
                        </span>

                        {/* 脏点与关闭按钮复用同一 16px 槽位，给标题留足阅读宽度 */}
                        <div className="relative flex h-4 w-4 shrink-0 items-center justify-center">
                          {tab.isDirty && (
                            <span
                              className="h-2 w-2 rounded-full group-hover:hidden"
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
                            aria-label={`关闭 ${tab.title}`}
                            className={`flex h-4 w-4 items-center justify-center rounded transition-opacity hover:bg-[var(--wf-hover)] ${
                              tab.isDirty
                                ? 'hidden group-hover:flex'
                                : active
                                ? 'opacity-55 hover:opacity-100'
                                : 'opacity-0 group-hover:opacity-75 hover:!opacity-100'
                            }`}
                          >
                            <X className="h-3 w-3" />
                          </button>
                        </div>
                      </div>
                    );
                  })}
                </div>

                {/* 多标签下拉快速切换器 */}
                {openTabs.length > 3 && (
                  <div ref={tabsMenuRef} className="relative shrink-0 px-1">
                    <button
                      type="button"
                      onClick={() => setTabsMenuOpen((v) => !v)}
                      title={`已打开 ${openTabs.length} 个标签页`}
                      aria-label="展开所有已打开标签页"
                      className="flex h-6 items-center gap-0.5 rounded-md px-1.5 text-[11px] transition-colors hover:bg-[var(--wf-hover)]"
                      style={{ color: 'var(--wf-text-muted)' }}
                    >
                      <span className="font-mono">{openTabs.length}</span>
                      <ChevronDown className="h-3 w-3" />
                    </button>
                    {tabsMenuOpen && (
                      <div
                        className="wf-animate-pop wf-popover-shadow absolute top-full right-0 z-40 mt-1 w-64 max-h-72 overflow-y-auto rounded-xl border p-1"
                        style={{ backgroundColor: 'var(--wf-surface)', borderColor: 'var(--wf-border-strong)' }}
                      >
                        {openTabs.map((t) => {
                          const isAct = t.path === activeTabPath;
                          return (
                            <div
                              key={t.path}
                              className="flex items-center gap-1.5 rounded-lg px-2 py-1.5 text-[12px] hover:bg-[var(--wf-hover)]"
                              style={{ backgroundColor: isAct ? 'var(--wf-accent-soft)' : undefined }}
                            >
                              <button
                                type="button"
                                onClick={() => {
                                  setActiveTabPath(t.path);
                                  setSelectedNodePath(t.path);
                                  setTabsMenuOpen(false);
                                }}
                                className="min-w-0 flex-1 truncate text-left"
                                style={{ color: isAct ? 'var(--wf-accent)' : 'var(--wf-text)' }}
                              >
                                {t.title}
                              </button>
                              <button
                                type="button"
                                onClick={() => requestCloseTab(t.path)}
                                className="flex h-5 w-5 shrink-0 items-center justify-center rounded hover:bg-[var(--wf-surface-2)]"
                                style={{ color: 'var(--wf-text-muted)' }}
                              >
                                <X className="h-3 w-3" />
                              </button>
                            </div>
                          );
                        })}
                      </div>
                    )}
                  </div>
                )}
              </div>

              {/* 右侧文档动作组：阅读与整理动作优先，所有控件统一 h-7 */}
              {activeTab && (
                <div className="ml-2 flex shrink-0 items-center gap-1">
                  {/* 一键置顶收藏 */}
                  <button
                    type="button"
                    onClick={() => void handleTogglePin(activeTab.path)}
                    title={activeTab.meta.pinned ? '取消置顶收藏' : '置顶此收藏页'}
                    aria-label={activeTab.meta.pinned ? '取消置顶' : '置顶'}
                    className="flex h-7 w-7 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
                    style={{
                      color: activeTab.meta.pinned ? 'var(--wf-warning)' : 'var(--wf-text-muted)',
                      backgroundColor: activeTab.meta.pinned ? 'color-mix(in srgb, var(--wf-warning) 12%, transparent)' : 'transparent',
                    }}
                  >
                    <Pin className="h-3.5 w-3.5 rotate-45" />
                  </button>

                  {/* 一键访问原始网页（仅当有来源 URL 时显示） */}
                  {activeSourceUrl && (
                    <button
                      type="button"
                      onClick={() => postNative({ type: 'open:external-url', url: activeSourceUrl })}
                      title={`打开原始网页：${activeSourceUrl}`}
                      aria-label="打开原始网页"
                      className="flex h-7 w-7 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
                      style={{ color: 'var(--wf-text-dim)' }}
                    >
                      <Globe className="h-3.5 w-3.5" />
                    </button>
                  )}

                  {/* 页内查找 (Ctrl+F) */}
                  {showPreview && (
                    <button
                      type="button"
                      onClick={() => setFindRequest({ query: '', nonce: Date.now() })}
                      title="在当前网页中查找 (Ctrl+F)"
                      aria-label="在当前网页中查找"
                      className="flex h-7 w-7 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
                      style={{ color: 'var(--wf-text-dim)' }}
                    >
                      <Search className="h-3.5 w-3.5" />
                    </button>
                  )}

                  {/* 整理与属性抽屉 */}
                  <button
                    type="button"
                    onClick={() => setMetaDrawerOpen((v) => !v)}
                    title="整理标题、文件夹与标签"
                    className="flex h-7 items-center gap-1 rounded-md px-2 text-[12px] font-medium transition-colors hover:bg-[var(--wf-hover)]"
                    style={{
                      backgroundColor: metaDrawerOpen ? 'var(--wf-accent-soft)' : 'transparent',
                      color: metaDrawerOpen ? 'var(--wf-accent)' : 'var(--wf-text-dim)',
                    }}
                  >
                    <Info className="h-3.5 w-3.5" />
                    <span>属性</span>
                    {activeTab.meta.tags.length > 0 && (
                      <span
                        className="rounded-full px-1.5 font-mono text-[10px]"
                        style={{ backgroundColor: 'var(--wf-surface)', color: 'var(--wf-text-dim)' }}
                      >
                        {activeTab.meta.tags.length}
                      </span>
                    )}
                  </button>

                  {/* 在系统浏览器打开 */}
                  <button
                    type="button"
                    onClick={() => void openSavedVersion(activeTab.path)}
                    title="在系统默认浏览器中打开 (Ctrl+Shift+B)"
                    aria-label="在系统默认浏览器中打开"
                    className="flex h-7 w-7 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
                    style={{ color: 'var(--wf-text-dim)' }}
                  >
                    <ExternalLink className="h-3.5 w-3.5" />
                  </button>

                  {/* 仅在源码/分屏或存在未保存修改时才显示编辑器相关按钮，阅读时零干扰 */}
                  {showEditor && (
                    <button
                      type="button"
                      onClick={() => setFormatTick((v) => v + 1)}
                      title="格式化 HTML 代码"
                      aria-label="格式化 HTML 代码"
                      className="flex h-7 w-7 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
                      style={{ color: 'var(--wf-text-dim)' }}
                    >
                      <Wand2 className="h-3.5 w-3.5" />
                    </button>
                  )}

                  {(showEditor || activeTab.isDirty || activeTab.diskChanged) && (
                    <button
                      type="button"
                      onClick={() => void saveTab(activeTab.path)}
                      title={activeTab.diskChanged ? '磁盘文件已变化，查看保存选项 (Ctrl+S)' : '保存 (Ctrl+S)'}
                      disabled={!activeTab.isDirty && !activeTab.diskChanged}
                      className="flex h-7 items-center gap-1 rounded-md px-2 text-[12px] font-medium transition-colors hover:opacity-90 disabled:opacity-45"
                      style={{
                        backgroundColor: activeTab.isDirty || activeTab.diskChanged ? 'var(--wf-accent)' : 'transparent',
                        color: activeTab.isDirty || activeTab.diskChanged ? 'var(--wf-accent-fg)' : 'var(--wf-text-dim)',
                      }}
                    >
                      <Save className="h-3.5 w-3.5" />
                      <span>保存</span>
                    </button>
                  )}

                  <span className="mx-0.5 h-4 w-px" style={{ backgroundColor: 'var(--wf-border)' }} />

                  {/* 精致 3 态视图切换：预览放首位 */}
                  <div
                    className="flex h-7 items-center rounded-lg p-0.5 text-[11px]"
                    style={{ backgroundColor: 'var(--wf-bg)', border: '1px solid var(--wf-border)' }}
                  >
                    {(
                      [
                        { id: 'preview', label: '预览', icon: Eye, tip: '沉浸预览 (Ctrl+3)' },
                        { id: 'split', label: '分屏', icon: Columns2, tip: '源码 + 实时预览 (Ctrl+2)' },
                        { id: 'source', label: '源码', icon: Code2, tip: '纯源码编辑 (Ctrl+1)' },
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
                          className="flex h-full items-center gap-1 rounded-md px-2 font-medium transition-all"
                          style={{
                            backgroundColor: active ? 'var(--wf-accent-soft)' : 'transparent',
                            color: active ? 'var(--wf-accent)' : 'var(--wf-text-muted)',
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
                      className="h-7 rounded-md px-2 text-[12px] hover:bg-[var(--wf-hover)]"
                      style={{ color: 'var(--wf-text-dim)' }}
                    >
                      {narrowSplitView === 'source' ? '看预览' : '看源码'}
                    </button>
                  )}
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
                onNewFile={() => setNewFileModal({ open: true, folder: activeFolderRef.current })}
                onScrapeUrl={() => setScrapeModal({ open: true, folder: activeFolderRef.current })}
                onOpenCommandPalette={() => setPaletteOpen(true)}
                onOpenFile={(p) => void openFile(p)}
                onSelectTag={(tag) => {
                  if (settings.sidebarCollapsed) updateSettings({ sidebarCollapsed: false });
                  setSelectedTag(tag);
                  setSidebarTab('files');
                }}
              />
            ) : (
              <div ref={workspaceRef} className="flex min-h-0 min-w-0 flex-1 overflow-hidden">
                {/* Monaco 源码区（按需懒加载：纯预览模式下完全不下载不解析 3.3MB Monaco） */}
                {showEditor && (
                  <div
                    className="min-h-0 overflow-hidden"
                    style={{ width: showPreview ? editorWidth : '100%' }}
                  >
                    <Suspense
                      fallback={
                        <div className="flex h-full w-full items-center justify-center text-[12px]" style={{ color: 'var(--wf-text-muted)' }}>
                          正在加载 HTML 源码编辑器…
                        </div>
                      }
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
                        readOnly={switchingVault || activeTab.contentLoaded === false}
                        formatTick={formatTick}
                        highlightQuery={activeTab.highlightQuery}
                        onChange={handleEditorChange}
                        onSaveShortcut={() => void saveTab()}
                        onCursorChange={(line, column) => setCursorPos({ line, column })}
                      />
                    </Suspense>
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
                      fragment={activeTab.previewFragment}
                      revision={activeTab.previewRevision}
                      viewport={settings.previewViewport}
                      zoom={previewZoom}
                      compactChrome={settings.viewMode === 'preview'}
                      findRequest={findRequest}
                      isDraggingSplitter={isDraggingSplit}
                      onViewportChange={(vp) => updateSettings({ previewViewport: vp })}
                      onZoomChange={(z) => updateSettings({ previewZoom: z })}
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

            {/* 右侧自动保存属性与整理面板 */}
            <MetadataDrawer
              key={vault.vaultId ?? vault.vaultPath}
              overlay={overlayProperties}
              visible={metaDrawerOpen}
              tab={activeTab}
              allTags={vault.tags}
              folders={vault.folders}
              onSaveMeta={handleSaveMeta}
              onMoveFile={handleMoveNode}
              onRevealInExplorer={(p) => void api.revealInExplorer(p)}
              onCopyPath={(p) => {
                void navigator.clipboard.writeText(p);
                notify('info', '已复制相对路径', p);
              }}
              onClose={() => setMetaDrawerOpen(false)}
              onDraftsChange={trackMetadataDrafts}
            />
          </div>

          {/* 底部真实 Windows ConPTY 集成终端（首次展开时才加载 xterm.js） */}
          {terminalMounted && (
            <Suspense fallback={null}>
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
            </Suspense>
          )}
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
            <span className="font-mono text-[11px]">
              Ln {cursorPos.line}, Col {cursorPos.column}
            </span>
          )}
          {activeTab && showPreview && previewZoom !== 100 && (
            <button
              type="button"
              onClick={() => updateSettings({ previewZoom: 100 })}
              title="点击重置阅读缩放至 100% (Ctrl+0)"
              className="rounded px-1 font-mono text-[11px] hover:bg-[var(--wf-hover)]"
              style={{ color: 'var(--wf-accent)' }}
            >
              {previewZoom}%
            </button>
          )}
          <span
            className="flex items-center gap-1 font-mono text-[11px]"
            title={`浏览器扩展本地接口已就绪 (http://127.0.0.1:${apiPort})`}
          >
            <Radio className="h-3 w-3" style={{ color: 'var(--wf-success)' }} />
            :{apiPort}
          </span>
          <button
            type="button"
            onClick={() => setUpdateDialog({})}
            title="点击检查 WebForge 更新"
            className="rounded px-1 font-semibold transition-colors hover:bg-[var(--wf-hover)]"
            style={{ color: 'var(--wf-accent)' }}
          >
            WebForge v{version}
          </button>
        </div>
      </footer>

      {/* ═══════════ 4. 标签页右键菜单 ═══════════ */}
      {tabContextMenu && (
        <div
          className="wf-animate-pop wf-popover-shadow fixed z-50 w-48 rounded-xl border p-1"
          style={{
            left: Math.min(tabContextMenu.x, window.innerWidth - 204),
            top: Math.min(tabContextMenu.y, window.innerHeight - 200),
            backgroundColor: 'var(--wf-surface)',
            borderColor: 'var(--wf-border-strong)',
          }}
          onMouseDown={(e) => e.stopPropagation()}
        >
          {[
            { icon: X, label: '关闭标签页', run: () => requestCloseTab(tabContextMenu.path) },
            {
              icon: X,
              label: '关闭其他标签页',
              run: () => {
                const others = openTabsRef.current.filter((t) => t.path !== tabContextMenu.path);
                guardDirtyAction(others, '关闭其他标签页前保存修改？', () => {
                  others.forEach((o) => forceCloseTab(o.path));
                });
              },
            },
            {
              icon: X,
              label: '关闭右侧标签页',
              run: () => {
                const idx = openTabsRef.current.findIndex((t) => t.path === tabContextMenu.path);
                const right = idx >= 0 ? openTabsRef.current.slice(idx + 1) : [];
                guardDirtyAction(right, '关闭右侧标签页前保存修改？', () => {
                  right.forEach((o) => forceCloseTab(o.path));
                });
              },
            },
            { icon: ExternalLink, label: '在浏览器中打开', run: () => void openSavedVersion(tabContextMenu.path) },
            {
              icon: Copy,
              label: '复制相对路径',
              run: () => {
                void navigator.clipboard.writeText(tabContextMenu.path);
                notify('info', '已复制路径', tabContextMenu.path);
              },
            },
          ].map(({ icon: Icon, label, run }) => (
            <button
              key={label}
              type="button"
              onClick={() => {
                setTabContextMenu(null);
                run();
              }}
              className="flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-left text-[12px] transition-colors hover:bg-[var(--wf-hover)]"
            >
              <Icon className="h-3.5 w-3.5 shrink-0 opacity-75" />
              <span>{label}</span>
            </button>
          ))}
        </div>
      )}

      {/* ═══════════ 5. 现代弹窗与浮层系统 ═══════════ */}
      <CommandPalette
        open={paletteOpen}
        files={vault.files}
        recentFiles={vault.recentFiles}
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

      {settingsModal.open && (
        <Suspense fallback={null}>
          <SettingsModal
            open={settingsModal.open}
            initialTab={settingsModal.tab}
            settings={settings}
            version={version}
            onUpdateSettings={updateSettings}
            onCheckUpdates={() => setUpdateDialog({})}
            onClose={() => setSettingsModal((s) => ({ ...s, open: false }))}
          />
        </Suspense>
      )}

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

      {gitModal.open && (
        <Suspense fallback={null}>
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
        </Suspense>
      )}

      <ConfirmModal state={confirmDialog} onClose={() => setConfirmDialog(null)} />
      {updateDialog && (
        <Suspense fallback={null}>
          <UpdateDialog
            key={updateDialog.installVersion ?? 'check'}
            currentVersion={version}
            installVersion={updateDialog.installVersion}
            onClose={() => setUpdateDialog(null)}
            onInstall={requestUpdateInstall}
            onCheckAgain={() => setUpdateDialog({})}
            onBeforeApply={verifyUpdateCanClose}
          />
        </Suspense>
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
