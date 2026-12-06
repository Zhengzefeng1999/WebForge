import React, { useEffect, useMemo, useRef, useState } from 'react';
import {
  ArrowDownAZ,
  ChevronRight,
  ChevronsDownUp,
  ChevronsUpDown,
  Clock,
  Copy,
  Crosshair,
  Ellipsis,
  ExternalLink,
  FileCode2,
  FilePlus2,
  Folder,
  FolderOpen,
  FolderPlus,
  FolderSearch,
  Globe,
  Hash,
  Pencil,
  Pin,
  PinOff,
  RefreshCw,
  Search,
  ShieldAlert,
  SlidersHorizontal,
  Trash2,
  Upload,
  X,
} from 'lucide-react';
import type { SearchResult, VaultSnapshot, VaultTreeNode } from '../types';
import { api, postNativeDropFiles } from '../api';

export type SidebarTab = 'files' | 'search' | 'tags';

interface SidebarProps {
  vault: VaultSnapshot;
  width: number;
  activeTab: SidebarTab;
  sortBy: 'name' | 'modified';
  activeFilePath: string | null;
  selectedNodePath: string | null;
  selectedTag: string | null;
  searchScope: string | null;
  contentRevision: number;
  searchTextRequest?: { query: string };
  onTabChange: (tab: SidebarTab) => void;
  onSortChange: (sort: 'name' | 'modified') => void;
  onSelectNode: (node: VaultTreeNode) => void;
  onOpenFile: (path: string, highlightQuery?: string) => void;
  onCreateFile: (folder: string) => void;
  onCreateFolder: (parentFolder: string) => void;
  onOpenScrape: (folder: string) => void;
  onImport: (targetFolder?: string) => void;
  onRefresh: () => void;
  onRenameInline: (fromPath: string, newBaseName: string, isDirectory: boolean) => Promise<void>;
  onMoveNode: (fromPath: string, targetFolder: string) => Promise<void>;
  onDeleteNode: (node: VaultTreeNode) => void;
  onTogglePin: (path: string) => void;
  onDuplicateFile: (path: string) => void;
  onOpenMetadata: (path: string) => void;
  onOpenExternal: (path: string) => void;
  onRevealInExplorer: (path: string) => void;
  onSelectTag: (tag: string | null) => void;
  onSetSearchScope: (folder: string | null) => void;
  onPickVault: () => void;
  renamingPath: string | null;
  onSetRenamingPath: (path: string | null) => void;
  onActiveFolderChange?: (folder: string) => void;
}

type SearchOutcome = { key: string } & (
  | { results: SearchResult[]; hasMore: boolean; error?: never }
  | { results?: never; hasMore?: never; error: string }
);

interface ContextMenuState {
  x: number;
  y: number;
  node: VaultTreeNode | null;
}

export const Sidebar: React.FC<SidebarProps> = ({
  vault,
  width,
  activeTab,
  sortBy,
  activeFilePath,
  selectedNodePath,
  selectedTag,
  searchScope,
  contentRevision,
  searchTextRequest,
  onTabChange,
  onSortChange,
  onSelectNode,
  onOpenFile,
  onCreateFile,
  onCreateFolder,
  onOpenScrape,
  onImport,
  onRefresh,
  onRenameInline,
  onMoveNode,
  onDeleteNode,
  onTogglePin,
  onDuplicateFile,
  onOpenMetadata,
  onOpenExternal,
  onRevealInExplorer,
  onSelectTag,
  onSetSearchScope,
  onPickVault,
  renamingPath,
  onSetRenamingPath,
  onActiveFolderChange,
}) => {
  const expandedStorageKey = vault.vaultPath ? `wf_expanded_dirs:${vault.vaultPath.toLowerCase()}` : null;
  const [expandedDirs, setExpandedDirs] = useState<Set<string>>(() => new Set());
  const [treeFilter, setTreeFilter] = useState('');
  const [tagFilter, setTagFilter] = useState('');
  const [renameDraft, setRenameDraft] = useState('');
  const [contextMenu, setContextMenu] = useState<ContextMenuState | null>(null);
  const [draggingNodePath, setDraggingNodePath] = useState<string | null>(null);
  const [dropTargetFolder, setDropTargetFolder] = useState<string | null>(null);
  const [externalDragOver, setExternalDragOver] = useState(false);

  const [searchQuery, setSearchQuery] = useState('');
  const [searchRetry, setSearchRetry] = useState(0);
  const [outcome, setOutcome] = useState<SearchOutcome | null>(null);
  const searchInputRef = useRef<HTMLInputElement>(null);
  const renameInputRef = useRef<HTMLInputElement>(null);
  const menuRef = useRef<HTMLDivElement>(null);
  const treeRef = useRef<HTMLDivElement>(null);
  const contextAnchorRef = useRef<HTMLElement | null>(null);
  const searchTerm = searchQuery.trim();
  const searchKey = JSON.stringify([vault.vaultId, vault.vaultPath, contentRevision, searchScope, searchTerm, searchRetry]);
  const visibleOutcome = outcome?.key === searchKey ? outcome : null;
  const searchResults = visibleOutcome?.results ?? [];
  const searching = Boolean(searchTerm && !visibleOutcome);

  useEffect(() => {
    if (activeTab !== 'search') return;
    const frame = requestAnimationFrame(() => searchInputRef.current?.focus());
    return () => cancelAnimationFrame(frame);
  }, [activeTab, searchTextRequest]);

  useEffect(() => {
    if (searchTextRequest) setSearchQuery(searchTextRequest.query);
  }, [searchTextRequest]);

  // 按 Vault 恢复已展开的目录状态
  useEffect(() => {
    if (!expandedStorageKey) {
      setExpandedDirs(new Set());
      return;
    }
    try {
      const raw = localStorage.getItem(expandedStorageKey);
      if (raw) {
        const parsed = JSON.parse(raw);
        if (Array.isArray(parsed)) {
          setExpandedDirs(new Set(parsed.filter((p): p is string => typeof p === 'string')));
          return;
        }
      }
    } catch {
      // ignore
    }
    setExpandedDirs(new Set());
  }, [expandedStorageKey]);

  const updateExpandedDirs = (updater: (prev: Set<string>) => Set<string>) => {
    setExpandedDirs((prev) => {
      const next = updater(prev);
      if (expandedStorageKey) {
        try {
          localStorage.setItem(expandedStorageKey, JSON.stringify([...next]));
        } catch {
          // ignore
        }
      }
      return next;
    });
  };

  // 自动展开当前打开文件的祖先目录
  useEffect(() => {
    if (!activeFilePath) return;
    const parts = activeFilePath.split('/');
    if (parts.length <= 1) return;
    updateExpandedDirs((prev) => {
      const next = new Set(prev);
      let acc = '';
      for (let i = 0; i < parts.length - 1; i++) {
        acc = acc ? `${acc}/${parts[i]}` : parts[i];
        next.add(acc);
      }
      return next;
    });
  }, [activeFilePath]);

  // 进入行内重命名模式时预填文件名并选中主体
  useEffect(() => {
    if (!renamingPath) return;
    const base = renamingPath.split('/').pop() || renamingPath;
    setRenameDraft(base);
    requestAnimationFrame(() => {
      const el = renameInputRef.current;
      if (!el) return;
      el.focus();
      const dot = base.lastIndexOf('.');
      el.setSelectionRange(0, dot > 0 ? dot : base.length);
    });
  }, [renamingPath]);

  // 关闭右键菜单
  useEffect(() => {
    if (!contextMenu) return;
    const close = (e: MouseEvent) => {
      if (menuRef.current && !menuRef.current.contains(e.target as Node)) {
        setContextMenu(null);
      }
    };
    const onEsc = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        setContextMenu(null);
        contextAnchorRef.current?.focus();
      }
    };
    menuRef.current?.querySelector('button')?.focus();
    window.addEventListener('mousedown', close);
    window.addEventListener('keydown', onEsc);
    return () => {
      window.removeEventListener('mousedown', close);
      window.removeEventListener('keydown', onEsc);
    };
  }, [contextMenu]);

  useEffect(() => {
    if (!vault.isOpen || activeTab !== 'search' || !searchTerm) return;
    const controller = new AbortController();
    const timer = window.setTimeout(async () => {
      try {
        const response = await api.searchContent(searchTerm, searchScope, controller.signal);
        if (!controller.signal.aborted) {
          setOutcome({ key: searchKey, results: response.results, hasMore: response.hasMore });
        }
      } catch (error) {
        if (!controller.signal.aborted) {
          setOutcome({ key: searchKey, error: error instanceof Error ? error.message : '检索失败' });
        }
      }
    }, 240);
    return () => {
      controller.abort();
      window.clearTimeout(timer);
    };
  }, [activeTab, searchKey, searchScope, searchTerm, vault.isOpen]);

  // 前端即时过滤与排序树（支持文件名、标题、标签筛选，按名称或最近修改排序，自动剪枝空目录）
  const filteredTree = useMemo(() => {
    const q = treeFilter.trim().toLowerCase();
    const tag = selectedTag?.toLowerCase() || '';

    const sortNodes = (nodes: VaultTreeNode[]): VaultTreeNode[] => {
      const copy = [...nodes];
      copy.sort((a, b) => {
        if (a.isDirectory !== b.isDirectory) return a.isDirectory ? -1 : 1;
        if (!a.isDirectory && a.isPinned !== b.isPinned) return a.isPinned ? -1 : 1;
        if (sortBy === 'modified' && !a.isDirectory) {
          const cmp = (b.lastModified || '').localeCompare(a.lastModified || '');
          if (cmp !== 0) return cmp;
        }
        return a.name.localeCompare(b.name, 'zh-CN');
      });
      return copy;
    };

    const filterNodes = (nodes: VaultTreeNode[]): VaultTreeNode[] => {
      const out: VaultTreeNode[] = [];
      for (const n of nodes) {
        if (n.isDirectory) {
          const children = filterNodes(n.children);
          if ((!q && !tag) || children.length > 0 || (!tag && n.name.toLowerCase().includes(q))) {
            out.push({ ...n, children });
          }
        } else {
          const matchTag = !tag || n.tags.some((t) => t.toLowerCase() === tag);
          const matchQ =
            !q ||
            n.name.toLowerCase().includes(q) ||
            n.fileName.toLowerCase().includes(q) ||
            n.relativePath.toLowerCase().includes(q) ||
            n.tags.some((t) => t.toLowerCase().includes(q));
          if (matchTag && matchQ) out.push(n);
        }
      }
      return sortNodes(out);
    };
    return filterNodes(vault.tree);
  }, [vault.tree, treeFilter, selectedTag, sortBy]);

  const forceExpand = Boolean(treeFilter.trim() || selectedTag);
  const visiblePaths = useMemo(() => {
    const paths: string[] = [];
    const walk = (nodes: VaultTreeNode[]) => {
      for (const node of nodes) {
        paths.push(node.relativePath);
        if (node.isDirectory && (forceExpand || expandedDirs.has(node.relativePath))) walk(node.children);
      }
    };
    walk(filteredTree);
    return paths;
  }, [expandedDirs, filteredTree, forceExpand]);
  const focusablePath = selectedNodePath && visiblePaths.includes(selectedNodePath) ? selectedNodePath : visiblePaths[0];

  const activeFolderForNew = useMemo(() => {
    if (!selectedNodePath) return '';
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
    const found = findNode(vault.tree);
    if (!found) return '';
    if (found.isDirectory) return found.relativePath;
    const idx = found.relativePath.lastIndexOf('/');
    return idx > 0 ? found.relativePath.slice(0, idx) : '';
  }, [selectedNodePath, vault.tree]);

  useEffect(() => {
    onActiveFolderChange?.(activeFolderForNew);
  }, [activeFolderForNew, onActiveFolderChange]);

  const toggleDir = (relPath: string) => {
    updateExpandedDirs((prev) => {
      const next = new Set(prev);
      if (next.has(relPath)) next.delete(relPath);
      else next.add(relPath);
      return next;
    });
  };

  const allDirPaths = useMemo(() => {
    const dirs: string[] = [];
    const walk = (nodes: VaultTreeNode[]) => {
      for (const n of nodes) {
        if (n.isDirectory) {
          dirs.push(n.relativePath);
          walk(n.children);
        }
      }
    };
    walk(vault.tree);
    return dirs;
  }, [vault.tree]);

  const allExpanded = allDirPaths.length > 0 && allDirPaths.every((d) => expandedDirs.has(d));

  const toggleExpandAll = () => {
    if (allExpanded) {
      updateExpandedDirs(() => new Set());
    } else {
      updateExpandedDirs(() => new Set(allDirPaths));
    }
  };

  const locateActiveFile = () => {
    if (!activeFilePath) return;
    const parts = activeFilePath.split('/');
    if (parts.length > 1) {
      updateExpandedDirs((prev) => {
        const next = new Set(prev);
        let acc = '';
        for (let i = 0; i < parts.length - 1; i++) {
          acc = acc ? `${acc}/${parts[i]}` : parts[i];
          next.add(acc);
        }
        return next;
      });
    }
    requestAnimationFrame(() => {
      const rows = treeRef.current?.querySelectorAll<HTMLElement>('[data-tree-path]');
      const row = rows ? Array.from(rows).find((r) => r.dataset.treePath === activeFilePath) : undefined;
      row?.scrollIntoView({ behavior: 'smooth', block: 'center' });
    });
  };

  const showContextMenu = (x: number, y: number, node: VaultTreeNode | null, anchor: HTMLElement) => {
    if (node) onSelectNode(node);
    contextAnchorRef.current = anchor;
    const menuHeight = node ? (node.isDirectory ? 250 : 350) : 180;
    setContextMenu({
      x: Math.max(8, Math.min(x, window.innerWidth - 218)),
      y: Math.max(44, Math.min(y, window.innerHeight - menuHeight - 8)),
      node,
    });
  };

  const openContextMenu = (event: React.MouseEvent<HTMLElement>, node: VaultTreeNode | null) => {
    event.preventDefault();
    event.stopPropagation();
    if (node && event.target instanceof HTMLInputElement) return;
    const anchor = event.currentTarget;
    if (node) anchor.focus();
    showContextMenu(event.clientX, event.clientY, node, anchor);
  };

  const activateNode = (node: VaultTreeNode) => {
    onSelectNode(node);
    if (node.isDirectory) toggleDir(node.relativePath);
    else onOpenFile(node.relativePath);
  };

  const onTreeKeyDown = (event: React.KeyboardEvent<HTMLDivElement>, node: VaultTreeNode, expanded: boolean) => {
    if (event.target !== event.currentTarget || event.nativeEvent.isComposing) return;
    const path = node.relativePath;
    const index = visiblePaths.indexOf(path);
    let nextPath: string | undefined;

    switch (event.key) {
      case 'ArrowUp':
        nextPath = visiblePaths[index - 1];
        break;
      case 'ArrowDown':
        nextPath = visiblePaths[index + 1];
        break;
      case 'Home':
        nextPath = visiblePaths[0];
        break;
      case 'End':
        nextPath = visiblePaths.at(-1);
        break;
      case 'ArrowLeft':
        if (node.isDirectory && expanded && !forceExpand) toggleDir(path);
        else nextPath = path.includes('/') ? path.slice(0, path.lastIndexOf('/')) : undefined;
        break;
      case 'ArrowRight':
        if (node.isDirectory && !expanded) toggleDir(path);
        else if (node.isDirectory) nextPath = node.children[0]?.relativePath;
        break;
      case 'Enter':
      case ' ':
        activateNode(node);
        break;
      case 'ContextMenu':
      case 'F10': {
        if (event.key === 'F10' && !event.shiftKey) return;
        const rect = event.currentTarget.getBoundingClientRect();
        showContextMenu(rect.left + 8, rect.bottom, node, event.currentTarget);
        break;
      }
      default:
        return;
    }
    event.preventDefault();
    const rows = treeRef.current?.querySelectorAll<HTMLElement>('[data-tree-path]');
    if (nextPath && rows) Array.from(rows).find((row) => row.dataset.treePath === nextPath)?.focus();
  };

  const commitInlineRename = async (node: VaultTreeNode) => {
    const draft = renameDraft.trim();
    onSetRenamingPath(null);
    if (!draft || draft === node.fileName) return;
    await onRenameInline(node.relativePath, draft, node.isDirectory);
  };

  // 处理外部文件拖拽导入
  const handleExternalDragOver = (e: React.DragEvent) => {
    if (draggingNodePath) return;
    if (e.dataTransfer.types.includes('Files')) {
      e.preventDefault();
      e.dataTransfer.dropEffect = 'copy';
      setExternalDragOver(true);
    }
  };

  const handleExternalDrop = (e: React.DragEvent, targetFolder: string) => {
    setExternalDragOver(false);
    setDropTargetFolder(null);
    if (draggingNodePath) return;
    if (e.dataTransfer.files && e.dataTransfer.files.length > 0) {
      e.preventDefault();
      e.stopPropagation();
      postNativeDropFiles(Array.from(e.dataTransfer.files), targetFolder);
    }
  };

  const renderTreeNodes = (nodes: VaultTreeNode[], depth: number) => {
    return nodes.map((node) => {
      const isExpanded = forceExpand || expandedDirs.has(node.relativePath);
      const isActive = !node.isDirectory && activeFilePath === node.relativePath;
      const isSelected = selectedNodePath === node.relativePath;
      const isRenaming = renamingPath === node.relativePath;
      const isDropHere = node.isDirectory && dropTargetFolder === node.relativePath;
      const childGroup = node.isDirectory && isExpanded && node.children.length
        ? `wf-tree-group-${encodeURIComponent(node.relativePath)}`
        : undefined;

      return (
        <div key={node.relativePath} role="none">
          <div
            draggable={!isRenaming}
            role="treeitem"
            data-tree-path={node.relativePath}
            tabIndex={node.relativePath === focusablePath ? 0 : -1}
            aria-level={depth + 1}
            aria-selected={isSelected}
            aria-expanded={node.isDirectory ? isExpanded : undefined}
            aria-current={isActive ? 'page' : undefined}
            aria-owns={childGroup}
            onFocus={(event) => {
              if (event.target === event.currentTarget) onSelectNode(node);
            }}
            onKeyDown={(event) => onTreeKeyDown(event, node, isExpanded)}
            onDragStart={(e) => {
              setDraggingNodePath(node.relativePath);
              e.dataTransfer.setData('text/webforge-node', node.relativePath);
              e.dataTransfer.effectAllowed = 'move';
            }}
            onDragEnd={() => {
              setDraggingNodePath(null);
              setDropTargetFolder(null);
            }}
            onDragOver={(e) => {
              if (draggingNodePath && node.isDirectory) {
                if (
                  draggingNodePath !== node.relativePath &&
                  !node.relativePath.startsWith(draggingNodePath + '/')
                ) {
                  e.preventDefault();
                  e.stopPropagation();
                  e.dataTransfer.dropEffect = 'move';
                  setDropTargetFolder(node.relativePath);
                }
              } else if (e.dataTransfer.types.includes('Files')) {
                e.preventDefault();
                e.stopPropagation();
                setExternalDragOver(true);
                const folder = node.isDirectory
                  ? node.relativePath
                  : node.relativePath.includes('/')
                  ? node.relativePath.slice(0, node.relativePath.lastIndexOf('/'))
                  : '';
                setDropTargetFolder(folder);
              }
            }}
            onDragLeave={() => {
              if (dropTargetFolder === node.relativePath) setDropTargetFolder(null);
            }}
            onDrop={(e) => {
              if (draggingNodePath && node.isDirectory) {
                e.preventDefault();
                e.stopPropagation();
                const src = draggingNodePath;
                setDraggingNodePath(null);
                setDropTargetFolder(null);
                if (src !== node.relativePath && !node.relativePath.startsWith(src + '/')) {
                  void onMoveNode(src, node.relativePath);
                }
              } else if (e.dataTransfer.files.length > 0) {
                const folder = node.isDirectory
                  ? node.relativePath
                  : node.relativePath.includes('/')
                  ? node.relativePath.slice(0, node.relativePath.lastIndexOf('/'))
                  : '';
                handleExternalDrop(e, folder);
              }
            }}
            onClick={(event) => {
              event.currentTarget.focus();
              activateNode(node);
            }}
            onContextMenu={(e) => openContextMenu(e, node)}
            title={node.isDirectory ? node.relativePath : `${node.name}\n${node.relativePath}`}
            className="group relative mx-1.5 my-[1px] flex h-[28px] cursor-pointer items-center gap-1.5 rounded-md pr-2 transition-colors"
            style={{
              paddingLeft: `${8 + depth * 14}px`,
              backgroundColor: isDropHere
                ? 'var(--wf-accent-soft)'
                : isActive
                ? 'var(--wf-accent-soft)'
                : isSelected
                ? 'var(--wf-hover)'
                : 'transparent',
              outline: isDropHere ? '1px solid var(--wf-accent)' : undefined,
              color: isActive ? 'var(--wf-accent)' : 'var(--wf-text)',
            }}
          >
            {/* 左侧活跃竖条 */}
            {isActive && (
              <span
                className="absolute top-1.5 bottom-1.5 left-0 w-[2.5px] rounded-full"
                style={{ backgroundColor: 'var(--wf-accent)' }}
              />
            )}

            {/* 折叠箭头 / 占位 */}
            {node.isDirectory ? (
              <ChevronRight
                className={`h-3.5 w-3.5 shrink-0 transition-transform duration-150 ${isExpanded ? 'rotate-90' : ''}`}
                style={{ color: 'var(--wf-text-muted)' }}
              />
            ) : (
              <span className="w-3.5 shrink-0" />
            )}

            {/* 图标 */}
            {node.isDirectory ? (
              isExpanded ? (
                <FolderOpen className="h-3.5 w-3.5 shrink-0" style={{ color: 'var(--wf-accent)' }} />
              ) : (
                <Folder className="h-3.5 w-3.5 shrink-0" style={{ color: 'var(--wf-text-dim)' }} />
              )
            ) : (
              <FileCode2
                className="h-3.5 w-3.5 shrink-0"
                style={{ color: isActive ? 'var(--wf-accent)' : 'var(--wf-text-muted)' }}
              />
            )}

            {/* 行内重命名输入 OR 显示名称 */}
            {isRenaming ? (
              <input
                ref={renameInputRef}
                value={renameDraft}
                onChange={(e) => setRenameDraft(e.target.value)}
                onClick={(e) => e.stopPropagation()}
                onBlur={() => void commitInlineRename(node)}
                onKeyDown={(e) => {
                  e.stopPropagation();
                  if (e.nativeEvent.isComposing) return;
                  if (e.key === 'Enter' || e.key === 'Escape') {
                    e.preventDefault();
                    if (e.key === 'Enter') void commitInlineRename(node);
                    else onSetRenamingPath(null);
                    requestAnimationFrame(() => treeRef.current?.querySelector<HTMLElement>('[role="treeitem"][tabindex="0"]')?.focus());
                  }
                }}
                className="h-[22px] min-w-0 flex-1 rounded border px-1.5 text-[12px] outline-none"
                style={{
                  backgroundColor: 'var(--wf-bg)',
                  borderColor: 'var(--wf-accent)',
                  color: 'var(--wf-text)',
                }}
              />
            ) : (
              <span className={`min-w-0 flex-1 truncate text-[12.5px] ${isActive ? 'font-medium' : ''}`}>
                {node.name}
              </span>
            )}

            {/* 置顶标记 + 悬停快捷整理按钮 */}
            {!isRenaming && (
              <div className="flex shrink-0 items-center gap-0.5">
                {!node.isDirectory && (
                  <div className="hidden items-center gap-0.5 group-hover:flex">
                    <button
                      type="button"
                      onClick={(e) => {
                        e.stopPropagation();
                        onTogglePin(node.relativePath);
                      }}
                      title={node.isPinned ? '取消置顶' : '置顶收藏'}
                      className="flex h-5 w-5 items-center justify-center rounded hover:bg-[var(--wf-surface-2)]"
                      style={{ color: node.isPinned ? 'var(--wf-warning)' : 'var(--wf-text-muted)' }}
                    >
                      <Pin className="h-3 w-3 rotate-45" />
                    </button>
                    <button
                      type="button"
                      onClick={(e) => {
                        e.stopPropagation();
                        onOpenMetadata(node.relativePath);
                      }}
                      title="整理属性与标签"
                      className="flex h-5 w-5 items-center justify-center rounded hover:bg-[var(--wf-surface-2)]"
                      style={{ color: 'var(--wf-text-muted)' }}
                    >
                      <SlidersHorizontal className="h-3 w-3" />
                    </button>
                  </div>
                )}
                {node.isDirectory && (
                  <button
                    type="button"
                    onClick={(e) => {
                      e.stopPropagation();
                      onOpenScrape(node.relativePath);
                    }}
                    title={`抓取网页到 ${node.name}`}
                    className="hidden h-5 w-5 items-center justify-center rounded hover:bg-[var(--wf-surface-2)] group-hover:flex"
                    style={{ color: 'var(--wf-text-muted)' }}
                  >
                    <Globe className="h-3 w-3" />
                  </button>
                )}
                {node.isPinned && (
                  <Pin className="h-3 w-3 shrink-0 rotate-45 group-hover:hidden" style={{ color: 'var(--wf-warning)' }} />
                )}
              </div>
            )}
          </div>

          {childGroup && (
            <div id={childGroup} role="group">{renderTreeNodes(node.children, depth + 1)}</div>
          )}
        </div>
      );
    });
  };

  return (
    <aside
      onDragOver={handleExternalDragOver}
      onDragLeave={(e) => {
        if (!e.currentTarget.contains(e.relatedTarget as Node)) {
          setExternalDragOver(false);
          setDropTargetFolder(null);
        }
      }}
      onDrop={(e) => handleExternalDrop(e, dropTargetFolder ?? '')}
      className="relative flex h-full shrink-0 flex-col border-r select-none"
      style={{
        width,
        backgroundColor: 'var(--wf-sidebar)',
        borderColor: 'var(--wf-border)',
      }}
    >
      {vault.isOpen && (
        <>
          <div
            className="grid shrink-0 grid-cols-[1fr_1.35fr_1fr] gap-0.5 border-b px-2 py-1.5 text-[12px]"
            style={{ borderColor: 'var(--wf-border)' }}
            aria-label="侧栏视图"
          >
            {([
              { id: 'files', label: '文件' },
              { id: 'search', label: '全文搜索' },
              { id: 'tags', label: '标签' },
            ] as const).map(({ id, label }) => {
              const active = activeTab === id;
              return (
                <button
                  key={id}
                  type="button"
                  onClick={() => onTabChange(id)}
                  aria-pressed={active}
                  className="min-h-7 rounded-md px-1 font-semibold hover:bg-[var(--wf-hover)]"
                  style={{
                    backgroundColor: active ? 'var(--wf-accent-soft)' : undefined,
                    color: active ? 'var(--wf-accent)' : 'var(--wf-text-dim)',
                  }}
                >
                  {label}
                </button>
              );
            })}
          </div>

          {activeTab === 'files' && (
            <div className="flex shrink-0 items-center gap-1 px-2 pt-2">
              <button
                type="button"
                onClick={() => onOpenScrape(activeFolderForNew)}
                title={activeFolderForNew ? `抓取网页到 ${activeFolderForNew}` : '从 URL 抓取网页'}
                className="flex min-h-8 flex-1 items-center justify-center gap-1 whitespace-nowrap rounded-md border px-1.5 text-[12px] font-semibold hover:opacity-90"
                style={{ backgroundColor: 'var(--wf-accent-soft)', borderColor: 'color-mix(in srgb, var(--wf-accent) 32%, transparent)', color: 'var(--wf-accent)' }}
              >
                <Globe className="h-3.5 w-3.5" />
                抓取网页
              </button>
              <button
                type="button"
                onClick={() => onImport(activeFolderForNew)}
                title={activeFolderForNew ? `导入 HTML 到 ${activeFolderForNew}` : '导入本地 HTML 文件'}
                className="flex min-h-8 flex-1 items-center justify-center gap-1 whitespace-nowrap rounded-md border px-1.5 text-[12px] font-medium hover:bg-[var(--wf-hover)]"
                style={{ borderColor: 'var(--wf-border-strong)', color: 'var(--wf-text-dim)' }}
              >
                <Upload className="h-3.5 w-3.5" />
                导入
              </button>
              <details
                className="relative shrink-0"
                onBlur={(event) => {
                  if (!event.currentTarget.contains(event.relatedTarget as Node | null)) {
                    event.currentTarget.open = false;
                  }
                }}
                onKeyDown={(event) => {
                  if (event.key === 'Escape' && event.currentTarget.open) {
                    event.currentTarget.open = false;
                    event.currentTarget.querySelector('summary')?.focus();
                  }
                }}
              >
                <summary
                  title="更多文件操作"
                  aria-label="更多文件操作"
                  className="flex h-8 w-8 cursor-pointer list-none items-center justify-center rounded-md hover:bg-[var(--wf-hover)] [&::-webkit-details-marker]:hidden"
                  style={{ color: 'var(--wf-text-dim)' }}
                >
                  <Ellipsis className="h-4 w-4" />
                </summary>
                <div
                  className="wf-popover-shadow absolute top-full right-0 z-30 mt-1 w-44 rounded-xl border p-1"
                  style={{ borderColor: 'var(--wf-border-strong)', backgroundColor: 'var(--wf-surface)' }}
                >
                  {[
                    { icon: FolderPlus, label: '新建文件夹', run: () => onCreateFolder(activeFolderForNew) },
                    { icon: FilePlus2, label: '新建空白 HTML', run: () => onCreateFile(activeFolderForNew) },
                    { icon: RefreshCw, label: '刷新文件树', run: onRefresh },
                  ].map(({ icon: Icon, label, run }) => (
                    <button
                      key={label}
                      type="button"
                      onClick={(event) => {
                        const details = event.currentTarget.closest('details');
                        if (details) {
                          details.open = false;
                          details.querySelector('summary')?.focus();
                        }
                        run();
                      }}
                      className="flex w-full items-center gap-2 rounded-lg px-2 py-1.5 text-left text-[12px] hover:bg-[var(--wf-hover)]"
                    >
                      <Icon className="h-3.5 w-3.5 shrink-0 opacity-80" />
                      {label}
                    </button>
                  ))}
                </div>
              </details>
            </div>
          )}
        </>
      )}

      {/* 源码仓库安全警报条 */}
      {vault.isOpen && vault.sourceRepoWarning && (
        <div
          className="mx-2 mt-2 flex items-start gap-2 rounded-lg border p-2 text-[11px] leading-relaxed"
          style={{
            backgroundColor: 'color-mix(in srgb, var(--wf-warning) 10%, transparent)',
            borderColor: 'color-mix(in srgb, var(--wf-warning) 35%, transparent)',
            color: 'var(--wf-warning)',
          }}
        >
          <ShieldAlert className="mt-0.5 h-3.5 w-3.5 shrink-0" />
          <span>{vault.sourceRepoWarning}</span>
        </div>
      )}

      {!vault.isOpen ? (
        <div className="px-3 py-4">
          <button
            type="button"
            onClick={onPickVault}
            className="flex w-full items-center gap-2 rounded-md px-2 py-1.5 text-left text-[13px] hover:bg-[var(--wf-hover)]"
            style={{ color: 'var(--wf-text-dim)' }}
          >
            <FolderOpen className="h-4 w-4" />
            打开本地文件夹
          </button>
        </div>
      ) : activeTab === 'files' ? (
        /* ═══════════ 文件树视图 ═══════════ */
        <div className="flex min-h-0 flex-1 flex-col">
          {/* 快速筛选框 + 当前标签芯片 */}
          <div className="space-y-1.5 px-2 pt-2 pb-1.5">
            <div
              className="flex h-[28px] items-center gap-1.5 rounded-lg border px-2 transition-colors focus-within:border-[var(--wf-accent)]"
              style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)' }}
            >
              <Search className="h-3.5 w-3.5 shrink-0" style={{ color: 'var(--wf-text-muted)' }} />
              <input
                value={treeFilter}
                onChange={(e) => setTreeFilter(e.target.value)}
                aria-label="筛选文件树"
                placeholder="筛选文件树（名称或标签）…"
                className="w-full bg-transparent text-[12px] outline-none placeholder:text-[var(--wf-text-muted)]"
                style={{ color: 'var(--wf-text)' }}
              />
              {treeFilter && (
                <button
                  type="button"
                  onClick={() => setTreeFilter('')}
                  aria-label="清除文件树筛选"
                  className="rounded p-0.5 hover:bg-[var(--wf-hover)]"
                  style={{ color: 'var(--wf-text-muted)' }}
                >
                  <X className="h-3 w-3" />
                </button>
              )}
            </div>

            {selectedTag && (
              <div className="flex items-center gap-1.5">
                <span
                  className="inline-flex items-center gap-1 rounded-full px-2 py-0.5 text-[11px] font-medium"
                  style={{ backgroundColor: 'var(--wf-accent-soft)', color: 'var(--wf-accent)' }}
                >
                  <Hash className="h-3 w-3" />
                  {selectedTag}
                  <button
                    type="button"
                    onClick={() => onSelectTag(null)}
                    className="ml-0.5 rounded-full p-0.5 hover:bg-black/15"
                    title="清除标签筛选"
                  >
                    <X className="h-2.5 w-2.5" />
                  </button>
                </span>
              </div>
            )}

            {/* 排序与目录树快捷控制条 */}
            <div className="flex items-center justify-between gap-1 px-0.5 pt-0.5 text-[11px]" style={{ color: 'var(--wf-text-muted)' }}>
              <button
                type="button"
                onClick={() => onSortChange(sortBy === 'name' ? 'modified' : 'name')}
                title={sortBy === 'name' ? '当前按名称排序，点击切换为按最近修改' : '当前按最近修改排序，点击切换为按名称'}
                className="inline-flex items-center gap-1 rounded px-1.5 py-0.5 transition-colors hover:bg-[var(--wf-hover)] hover:text-[var(--wf-text)]"
              >
                {sortBy === 'name' ? <ArrowDownAZ className="h-3 w-3" /> : <Clock className="h-3 w-3" style={{ color: 'var(--wf-accent)' }} />}
                <span>{sortBy === 'name' ? '按名称' : '按最近'}</span>
              </button>
              <div className="flex items-center gap-0.5">
                {activeFilePath && (
                  <button
                    type="button"
                    onClick={locateActiveFile}
                    title="在文件树中定位当前页"
                    aria-label="定位当前页"
                    className="flex h-5 w-5 items-center justify-center rounded transition-colors hover:bg-[var(--wf-hover)] hover:text-[var(--wf-text)]"
                  >
                    <Crosshair className="h-3 w-3" />
                  </button>
                )}
                {allDirPaths.length > 0 && (
                  <button
                    type="button"
                    onClick={toggleExpandAll}
                    title={allExpanded ? '折叠全部文件夹' : '展开全部文件夹'}
                    aria-label={allExpanded ? '折叠全部文件夹' : '展开全部文件夹'}
                    className="flex h-5 w-5 items-center justify-center rounded transition-colors hover:bg-[var(--wf-hover)] hover:text-[var(--wf-text)]"
                  >
                    {allExpanded ? <ChevronsDownUp className="h-3 w-3" /> : <ChevronsUpDown className="h-3 w-3" />}
                  </button>
                )}
              </div>
            </div>
          </div>

          {/* 根目录拖放区（仅在内部拖拽时出现） */}
          {draggingNodePath && (
            <div
              onDragOver={(e) => {
                e.preventDefault();
                setDropTargetFolder('__ROOT__');
              }}
              onDragLeave={() => {
                if (dropTargetFolder === '__ROOT__') setDropTargetFolder(null);
              }}
              onDrop={(e) => {
                e.preventDefault();
                const src = draggingNodePath;
                setDraggingNodePath(null);
                setDropTargetFolder(null);
                if (src.includes('/')) {
                  void onMoveNode(src, '');
                }
              }}
              className="mx-2 mb-1 rounded-lg border border-dashed py-1.5 text-center text-[11px] transition-colors"
              style={{
                borderColor: dropTargetFolder === '__ROOT__' ? 'var(--wf-accent)' : 'var(--wf-border-strong)',
                backgroundColor: dropTargetFolder === '__ROOT__' ? 'var(--wf-accent-soft)' : 'transparent',
                color: 'var(--wf-text-dim)',
              }}
            >
              拖放到此处移至 Vault 根目录
            </div>
          )}

          {/* 树节点滚动区 */}
          <div
            ref={treeRef}
            data-vault-tree
            role="tree"
            aria-label="HTML 文件树"
            onContextMenu={(e) => openContextMenu(e, null)}
            className="min-h-0 flex-1 overflow-y-auto py-1"
          >
            {filteredTree.length === 0 ? (
              <div className="px-4 py-10 text-center text-[12px]" style={{ color: 'var(--wf-text-muted)' }}>
                {treeFilter || selectedTag
                  ? '没有匹配条件的页面'
                  : '文件夹中还没有 HTML 页面。拖入文件或使用上方的操作。'}
              </div>
            ) : (
              renderTreeNodes(filteredTree, 0)
            )}
          </div>
        </div>
      ) : activeTab === 'search' ? (
        /* ═══════════ 全文搜索视图 ═══════════ */
        <div className="flex min-h-0 flex-1 flex-col">
          <div className="space-y-1.5 border-b px-2.5 py-2" style={{ borderColor: 'var(--wf-border)' }}>
            <div
              className="flex h-[30px] items-center gap-1.5 rounded-lg border px-2 focus-within:border-[var(--wf-accent)]"
              style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)' }}
            >
              <Search className="h-3.5 w-3.5 shrink-0" style={{ color: 'var(--wf-accent)' }} />
              <input
                ref={searchInputRef}
                value={searchQuery}
                onChange={(e) => setSearchQuery(e.target.value)}
                aria-label="全文搜索"
                placeholder="搜索正文与标题…"
                className="w-full bg-transparent text-[12px] outline-none placeholder:text-[var(--wf-text-muted)]"
                style={{ color: 'var(--wf-text)' }}
              />
              {searchQuery && (
                <button
                  type="button"
                  onClick={() => setSearchQuery('')}
                  aria-label="清除全文搜索"
                  className="rounded p-0.5 hover:bg-[var(--wf-hover)]"
                  style={{ color: 'var(--wf-text-muted)' }}
                >
                  <X className="h-3 w-3" />
                </button>
              )}
            </div>

            {/* 清晰可见且可一键清除的文件夹限定范围芯片 */}
            {searchScope && (
              <div className="flex items-center justify-between gap-1 rounded-md px-2 py-1 text-[11px]" style={{ backgroundColor: 'var(--wf-accent-soft)', color: 'var(--wf-accent)' }}>
                <span className="flex items-center gap-1 truncate">
                  <FolderSearch className="h-3 w-3 shrink-0" />
                  <span className="truncate">范围：{searchScope}</span>
                </span>
                <button
                  type="button"
                  onClick={() => onSetSearchScope(null)}
                  className="shrink-0 rounded p-0.5 hover:bg-black/15"
                  title="恢复全局搜索"
                  aria-label="清除搜索范围"
                >
                  <X className="h-3 w-3" />
                </button>
              </div>
            )}
          </div>

          <div className="min-h-0 flex-1 overflow-y-auto p-2">
            {searching ? (
              <div className="py-8 text-center text-[12px]" role="status" style={{ color: 'var(--wf-text-muted)' }}>
                正在搜索…
              </div>
            ) : !searchTerm ? (
              <div className="px-3 py-10 text-center text-[12px] leading-relaxed" style={{ color: 'var(--wf-text-muted)' }}>
                输入关键词，搜索当前文件夹中的 HTML 正文与标题。
              </div>
            ) : visibleOutcome?.error ? (
              <div className="py-8 text-center text-[12px]" role="status">
                <p style={{ color: 'var(--wf-error)' }} title={visibleOutcome.error}>全文搜索失败</p>
                <button
                  type="button"
                  onClick={() => setSearchRetry((value) => value + 1)}
                  className="mt-2 rounded-md border px-2.5 py-1.5 hover:bg-[var(--wf-hover)]"
                  style={{ borderColor: 'var(--wf-border-strong)' }}
                >
                  重试
                </button>
              </div>
            ) : searchResults.length === 0 ? (
              <div className="py-10 text-center text-[12px]" role="status" style={{ color: 'var(--wf-text-muted)' }}>
                未找到包含「{searchTerm}」的页面
              </div>
            ) : (
              <div className="space-y-1.5">
                <div className="px-1 text-[12px]" role="status" style={{ color: 'var(--wf-text-muted)' }}>
                  {visibleOutcome?.hasMore
                    ? `已显示前 ${searchResults.length} 个匹配页面，可缩小范围继续查找`
                    : `找到 ${searchResults.length} 个匹配页面`}
                </div>
                {searchResults.map((item) => {
                  const s = item.snippet || '';
                  const before = item.matchLength > 0 ? s.slice(0, item.matchStart) : s;
                  const hit = item.matchLength > 0 ? s.slice(item.matchStart, item.matchStart + item.matchLength) : '';
                  const after = item.matchLength > 0 ? s.slice(item.matchStart + item.matchLength) : '';

                  return (
                    <button
                      key={item.fileInfo.relativePath}
                      type="button"
                      onClick={() => onOpenFile(item.fileInfo.relativePath, searchTerm)}
                      className="w-full rounded-lg border p-2 text-left transition-colors hover:border-[var(--wf-accent)] hover:bg-[var(--wf-hover)]"
                      style={{
                        backgroundColor: 'var(--wf-bg)',
                        borderColor: 'var(--wf-border)',
                      }}
                    >
                      <div className="flex items-center justify-between gap-2">
                        <span className="truncate text-[12px] font-semibold" style={{ color: 'var(--wf-text)' }}>
                          {item.fileInfo.title || item.fileInfo.fileName}
                        </span>
                        <span
                          className="shrink-0 rounded-full px-1.5 py-0.2 font-mono text-[10.5px] font-medium"
                          style={{ backgroundColor: 'var(--wf-surface)', color: 'var(--wf-text-dim)' }}
                        >
                          {item.matchCount} 处
                        </span>
                      </div>
                      <div className="mt-0.5 truncate font-mono text-[11px]" style={{ color: 'var(--wf-text-muted)' }}>
                        {item.fileInfo.relativePath}
                      </div>
                      {s && (
                        <p className="mt-1.5 line-clamp-3 text-[11px] leading-relaxed" style={{ color: 'var(--wf-text-dim)' }}>
                          {before}
                          {hit && (
                            <mark
                              className="rounded px-0.5 font-medium"
                              style={{ backgroundColor: 'var(--wf-accent-soft)', color: 'var(--wf-accent)' }}
                            >
                              {hit}
                            </mark>
                          )}
                          {after}
                        </p>
                      )}
                    </button>
                  );
                })}
              </div>
            )}
          </div>
        </div>
      ) : (
        /* ═══════════ 标签视图 ═══════════ */
        <div className="flex min-h-0 flex-1 flex-col overflow-y-auto p-2.5">
          {vault.tags.length === 0 ? (
            <div className="px-3 py-10 text-center text-[12px] leading-relaxed" style={{ color: 'var(--wf-text-muted)' }}>
              暂无标签。打开任意页面并点击右上角「属性」即可为页面添加分类标签。
            </div>
          ) : (
            <div className="space-y-1">
              {vault.tags.length > 6 && (
                <div
                  className="mb-2 flex h-[28px] items-center gap-1.5 rounded-lg border px-2 focus-within:border-[var(--wf-accent)]"
                  style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)' }}
                >
                  <Search className="h-3.5 w-3.5 shrink-0" style={{ color: 'var(--wf-text-muted)' }} />
                  <input
                    value={tagFilter}
                    onChange={(e) => setTagFilter(e.target.value)}
                    placeholder="筛选标签…"
                    className="w-full bg-transparent text-[12px] outline-none placeholder:text-[var(--wf-text-muted)]"
                    style={{ color: 'var(--wf-text)' }}
                  />
                  {tagFilter && (
                    <button type="button" onClick={() => setTagFilter('')} className="rounded p-0.5 hover:bg-[var(--wf-hover)]">
                      <X className="h-3 w-3" />
                    </button>
                  )}
                </div>
              )}
              <div className="mb-1.5 flex items-center justify-between px-1">
                <span className="text-[11px]" style={{ color: 'var(--wf-text-muted)' }}>
                  共 {vault.tags.length} 个标签（点击筛选）
                </span>
                {selectedTag && (
                  <button
                    type="button"
                    onClick={() => onSelectTag(null)}
                    className="text-[11px] hover:underline"
                    style={{ color: 'var(--wf-accent)' }}
                  >
                    清除筛选
                  </button>
                )}
              </div>
              {vault.tags
                .filter((t) => !tagFilter.trim() || t.name.toLowerCase().includes(tagFilter.trim().toLowerCase()))
                .map((tag) => {
                  const active = selectedTag?.toLowerCase() === tag.name.toLowerCase();
                  return (
                    <button
                      key={tag.name}
                      type="button"
                      onClick={() => {
                        const next = active ? null : tag.name;
                        onSelectTag(next);
                        if (next) onTabChange('files');
                      }}
                      className="flex w-full items-center justify-between rounded-lg px-2.5 py-1.5 text-left transition-colors hover:bg-[var(--wf-hover)]"
                      style={{
                        backgroundColor: active ? 'var(--wf-accent-soft)' : 'transparent',
                        color: active ? 'var(--wf-accent)' : 'var(--wf-text)',
                      }}
                    >
                      <span className="flex min-w-0 items-center gap-2">
                        <span className="h-2 w-2 shrink-0 rounded-full" style={{ backgroundColor: tag.color }} />
                        <span className="truncate text-[12px] font-medium">#{tag.name}</span>
                      </span>
                      <span
                        className="rounded-full px-1.5 py-0.5 font-mono text-[11px]"
                        style={{ backgroundColor: 'var(--wf-surface)', color: 'var(--wf-text-dim)' }}
                      >
                        {tag.fileCount}
                      </span>
                    </button>
                  );
                })}
            </div>
          )}
        </div>
      )}

      {/* 外部 OS 文件拖拽覆盖提示 */}
      {externalDragOver && (
        <div
          className="pointer-events-none absolute inset-2 z-30 flex flex-col items-center justify-center rounded-xl border-2 border-dashed backdrop-blur-sm"
          style={{
            borderColor: 'var(--wf-accent)',
            backgroundColor: 'color-mix(in srgb, var(--wf-bg) 82%, transparent)',
          }}
        >
          <Upload className="mb-2 h-7 w-7" style={{ color: 'var(--wf-accent)' }} />
          <div className="text-[13px] font-semibold">松开以导入 HTML 文件</div>
          <div className="mt-0.5 text-[11px]" style={{ color: 'var(--wf-text-dim)' }}>
            目标位置：{dropTargetFolder || 'Vault 根目录'}
          </div>
        </div>
      )}

      {/* 右键上下文菜单 */}
      {contextMenu && (
        <div
          ref={menuRef}
          className="wf-animate-pop fixed z-50 w-52 overflow-hidden rounded-xl border p-1 shadow-2xl"
          style={{
            left: contextMenu.x,
            top: contextMenu.y,
            backgroundColor: 'var(--wf-surface)',
            borderColor: 'var(--wf-border-strong)',
          }}
        >
          {(() => {
            const node = contextMenu.node;
            const folder = !node
              ? ''
              : node.isDirectory
              ? node.relativePath
              : node.relativePath.includes('/')
              ? node.relativePath.slice(0, node.relativePath.lastIndexOf('/'))
              : '';

            const MenuItem = ({
              icon: Icon,
              label,
              shortcut,
              danger,
              onClick,
            }: {
              icon: React.FC<{ className?: string }>;
              label: string;
              shortcut?: string;
              danger?: boolean;
              onClick: () => void;
            }) => (
              <button
                type="button"
                onClick={() => {
                  contextAnchorRef.current?.focus();
                  setContextMenu(null);
                  onClick();
                }}
                className="flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-left text-[12px] transition-colors hover:bg-[var(--wf-hover)]"
                style={{ color: danger ? 'var(--wf-error)' : 'var(--wf-text)' }}
              >
                <Icon className="h-3.5 w-3.5 shrink-0 opacity-80" />
                <span className="flex-1 truncate">{label}</span>
                {shortcut && (
                  <kbd className="text-[10px]" style={{ color: 'var(--wf-text-muted)' }}>
                    {shortcut}
                  </kbd>
                )}
              </button>
            );

            return (
              <>
                <MenuItem icon={FilePlus2} label="在此新建 HTML 页面" onClick={() => onCreateFile(folder)} />
                <MenuItem icon={FolderPlus} label="在此新建子文件夹" onClick={() => onCreateFolder(folder)} />
                <MenuItem icon={Globe} label="抓取网页到此目录" onClick={() => onOpenScrape(folder)} />
                <MenuItem icon={Upload} label="导入 HTML 到此目录" onClick={() => onImport(folder)} />

                {node && (
                  <>
                    <div className="my-1 border-t" style={{ borderColor: 'var(--wf-border)' }} />
                    {node.isDirectory ? (
                      <MenuItem
                        icon={FolderSearch}
                        label="在此文件夹中搜索"
                        onClick={() => {
                          onSetSearchScope(node.relativePath);
                          onTabChange('search');
                        }}
                      />
                    ) : (
                      <>
                        <MenuItem
                          icon={SlidersHorizontal}
                          label="编辑标题与标签"
                          onClick={() => onOpenMetadata(node.relativePath)}
                        />
                        <MenuItem
                          icon={node.isPinned ? PinOff : Pin}
                          label={node.isPinned ? '取消置顶' : '置顶此页面'}
                          onClick={() => onTogglePin(node.relativePath)}
                        />
                        <MenuItem
                          icon={Copy}
                          label="创建副本"
                          onClick={() => onDuplicateFile(node.relativePath)}
                        />
                        <MenuItem
                          icon={ExternalLink}
                          label="在默认浏览器打开"
                          onClick={() => onOpenExternal(node.relativePath)}
                        />
                      </>
                    )}
                    <MenuItem
                      icon={FolderOpen}
                      label="在资源管理器中显示"
                      onClick={() => onRevealInExplorer(node.relativePath)}
                    />
                    <div className="my-1 border-t" style={{ borderColor: 'var(--wf-border)' }} />
                    <MenuItem
                      icon={Pencil}
                      label="重命名"
                      shortcut="F2"
                      onClick={() => onSetRenamingPath(node.relativePath)}
                    />
                    <MenuItem
                      icon={Trash2}
                      label="删除"
                      shortcut="Del"
                      danger
                      onClick={() => onDeleteNode(node)}
                    />
                  </>
                )}
              </>
            );
          })()}
        </div>
      )}
    </aside>
  );
};
