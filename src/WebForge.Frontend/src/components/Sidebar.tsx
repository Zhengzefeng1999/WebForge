import React, { useEffect, useMemo, useRef, useState } from 'react';
import {
  ChevronRight,
  Copy,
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
  activeFilePath: string | null;
  selectedNodePath: string | null;
  selectedTag: string | null;
  searchScope: string | null;
  onTabChange: (tab: SidebarTab) => void;
  onSelectNode: (node: VaultTreeNode) => void;
  onOpenFile: (path: string) => void;
  onCreateFile: (folder: string) => void;
  onCreateFolder: (parentFolder: string) => void;
  onOpenScrape: (folder: string) => void;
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
}

interface ContextMenuState {
  x: number;
  y: number;
  node: VaultTreeNode | null;
}

export const Sidebar: React.FC<SidebarProps> = ({
  vault,
  width,
  activeTab,
  activeFilePath,
  selectedNodePath,
  selectedTag,
  searchScope,
  onTabChange,
  onSelectNode,
  onOpenFile,
  onCreateFile,
  onCreateFolder,
  onOpenScrape,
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
}) => {
  const [expandedDirs, setExpandedDirs] = useState<Set<string>>(new Set());
  const [treeFilter, setTreeFilter] = useState('');
  const [renameDraft, setRenameDraft] = useState('');
  const [contextMenu, setContextMenu] = useState<ContextMenuState | null>(null);
  const [draggingNodePath, setDraggingNodePath] = useState<string | null>(null);
  const [dropTargetFolder, setDropTargetFolder] = useState<string | null>(null);
  const [externalDragOver, setExternalDragOver] = useState(false);

  // 全文搜索状态
  const [searchQuery, setSearchQuery] = useState('');
  const [searchResults, setSearchResults] = useState<SearchResult[]>([]);
  const [searching, setSearching] = useState(false);
  const searchInputRef = useRef<HTMLInputElement>(null);
  const renameInputRef = useRef<HTMLInputElement>(null);
  const menuRef = useRef<HTMLDivElement>(null);

  // 切换到搜索 tab 时自动聚焦
  useEffect(() => {
    if (activeTab === 'search') {
      requestAnimationFrame(() => searchInputRef.current?.focus());
    }
  }, [activeTab]);

  // 自动展开当前打开文件的祖先目录
  useEffect(() => {
    if (!activeFilePath) return;
    const parts = activeFilePath.split('/');
    if (parts.length <= 1) return;
    setExpandedDirs((prev) => {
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
      if (e.key === 'Escape') setContextMenu(null);
    };
    window.addEventListener('mousedown', close);
    window.addEventListener('keydown', onEsc);
    return () => {
      window.removeEventListener('mousedown', close);
      window.removeEventListener('keydown', onEsc);
    };
  }, [contextMenu]);

  // 防抖全文搜索
  useEffect(() => {
    if (!vault.isOpen) return;
    const q = searchQuery.trim();
    if (!q) {
      setSearchResults([]);
      setSearching(false);
      return;
    }
    let cancelled = false;
    setSearching(true);
    const timer = window.setTimeout(async () => {
      try {
        const res = await api.searchContent(q, searchScope);
        if (!cancelled) setSearchResults(res.results);
      } catch {
        if (!cancelled) setSearchResults([]);
      } finally {
        if (!cancelled) setSearching(false);
      }
    }, 240);
    return () => {
      cancelled = true;
      window.clearTimeout(timer);
    };
  }, [searchQuery, searchScope, vault.isOpen, vault.fileCount]);

  // 前端即时过滤树（支持文件名、标题、标签筛选，自动剪枝空目录）
  const filteredTree = useMemo(() => {
    const q = treeFilter.trim().toLowerCase();
    const tag = selectedTag?.toLowerCase() || '';
    if (!q && !tag) return vault.tree;

    const filterNodes = (nodes: VaultTreeNode[]): VaultTreeNode[] => {
      const out: VaultTreeNode[] = [];
      for (const n of nodes) {
        if (n.isDirectory) {
          const children = filterNodes(n.children);
          if (children.length > 0 || (!tag && n.name.toLowerCase().includes(q))) {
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
      return out;
    };
    return filterNodes(vault.tree);
  }, [vault.tree, treeFilter, selectedTag]);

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

  const toggleDir = (relPath: string) => {
    setExpandedDirs((prev) => {
      const next = new Set(prev);
      if (next.has(relPath)) next.delete(relPath);
      else next.add(relPath);
      return next;
    });
  };

  const openContextMenu = (e: React.MouseEvent, node: VaultTreeNode | null) => {
    e.preventDefault();
    e.stopPropagation();
    if (node) onSelectNode(node);
    const menuW = 210;
    const menuH = node ? (node.isDirectory ? 220 : 310) : 140;
    const x = Math.min(e.clientX, window.innerWidth - menuW - 8);
    const y = Math.min(e.clientY, window.innerHeight - menuH - 8);
    setContextMenu({ x: Math.max(8, x), y: Math.max(44, y), node });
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
    const forceExpand = Boolean(treeFilter.trim() || selectedTag);

    return nodes.map((node) => {
      const isExpanded = forceExpand || expandedDirs.has(node.relativePath);
      const isActive = !node.isDirectory && activeFilePath === node.relativePath;
      const isSelected = selectedNodePath === node.relativePath;
      const isRenaming = renamingPath === node.relativePath;
      const isDropHere = node.isDirectory && dropTargetFolder === node.relativePath;

      return (
        <div key={node.relativePath}>
          <div
            draggable={!isRenaming}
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
            onClick={() => {
              onSelectNode(node);
              if (node.isDirectory) {
                toggleDir(node.relativePath);
              } else {
                onOpenFile(node.relativePath);
              }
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
              outline: isDropHere ? '1px solid var(--wf-accent)' : 'none',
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
                  if (e.key === 'Enter') void commitInlineRename(node);
                  if (e.key === 'Escape') onSetRenamingPath(null);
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

            {/* 置顶标记 */}
            {node.isPinned && !isRenaming && (
              <Pin className="h-3 w-3 shrink-0 rotate-45" style={{ color: 'var(--wf-warning)' }} />
            )}
          </div>

          {node.isDirectory && isExpanded && node.children.length > 0 && (
            <div>{renderTreeNodes(node.children, depth + 1)}</div>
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
      {/* 顶部模式切换 + 快捷操作 */}
      <div
        className="flex h-[36px] shrink-0 items-center justify-between border-b px-2"
        style={{ borderColor: 'var(--wf-border)' }}
      >
        <div
          className="flex items-center rounded-lg p-0.5 text-[11.5px]"
          style={{ backgroundColor: 'var(--wf-bg)' }}
        >
          {(
            [
              { id: 'files', label: '文件' },
              { id: 'search', label: '搜索' },
              { id: 'tags', label: '标签' },
            ] as const
          ).map((t) => {
            const active = activeTab === t.id;
            return (
              <button
                key={t.id}
                type="button"
                onClick={() => onTabChange(t.id)}
                className="rounded-md px-2.5 py-0.5 font-medium transition-all"
                style={{
                  backgroundColor: active ? 'var(--wf-surface)' : 'transparent',
                  color: active ? 'var(--wf-text)' : 'var(--wf-text-muted)',
                }}
              >
                {t.label}
              </button>
            );
          })}
        </div>

        {vault.isOpen && (
          <div className="flex items-center gap-0.5">
            <button
              type="button"
              onClick={() => onCreateFile(activeFolderForNew)}
              title="新建 HTML 页面 (Ctrl+N)"
              className="flex h-6 w-6 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
              style={{ color: 'var(--wf-text-dim)' }}
            >
              <FilePlus2 className="h-3.5 w-3.5" />
            </button>
            <button
              type="button"
              onClick={() => onCreateFolder(activeFolderForNew)}
              title="新建子文件夹"
              className="flex h-6 w-6 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
              style={{ color: 'var(--wf-text-dim)' }}
            >
              <FolderPlus className="h-3.5 w-3.5" />
            </button>
            <button
              type="button"
              onClick={() => onOpenScrape(activeFolderForNew)}
              title="从网页 URL 抓取并内联保存"
              className="flex h-6 w-6 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
              style={{ color: 'var(--wf-text-dim)' }}
            >
              <Globe className="h-3.5 w-3.5" />
            </button>
            <button
              type="button"
              onClick={onRefresh}
              title="刷新文件树 (F5)"
              className="flex h-6 w-6 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
              style={{ color: 'var(--wf-text-dim)' }}
            >
              <RefreshCw className="h-3.5 w-3.5" />
            </button>
          </div>
        )}
      </div>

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

      {/* 未打开 Vault 空状态 */}
      {!vault.isOpen ? (
        <div className="flex flex-1 flex-col items-center justify-center px-5 text-center">
          <div
            className="mb-3 flex h-12 w-12 items-center justify-center rounded-2xl border"
            style={{ backgroundColor: 'var(--wf-surface)', borderColor: 'var(--wf-border)' }}
          >
            <FolderOpen className="h-6 w-6" style={{ color: 'var(--wf-accent)' }} />
          </div>
          <div className="text-[13.5px] font-semibold">还没有打开 Vault</div>
          <p className="mt-1 text-[11.5px] leading-relaxed" style={{ color: 'var(--wf-text-muted)' }}>
            选择一个本地文件夹作为你的 HTML 网页知识库
          </p>
          <button
            type="button"
            onClick={onPickVault}
            className="mt-4 rounded-lg px-4 py-1.5 text-[12px] font-medium transition-opacity hover:opacity-90"
            style={{ backgroundColor: 'var(--wf-accent)', color: 'var(--wf-accent-fg)' }}
          >
            打开 Vault 文件夹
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
                placeholder="筛选文件名或标题…"
                className="w-full bg-transparent text-[12px] outline-none placeholder:text-[var(--wf-text-muted)]"
                style={{ color: 'var(--wf-text)' }}
              />
              {treeFilter && (
                <button
                  type="button"
                  onClick={() => setTreeFilter('')}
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
            onContextMenu={(e) => openContextMenu(e, null)}
            className="min-h-0 flex-1 overflow-y-auto py-1"
          >
            {filteredTree.length === 0 ? (
              <div className="px-4 py-10 text-center text-[12px]" style={{ color: 'var(--wf-text-muted)' }}>
                {treeFilter || selectedTag
                  ? '没有匹配条件的页面'
                  : 'Vault 还是空的，拖入 .html 文件或点击右上角新建'}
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
                placeholder="全文搜索 HTML 正文与标题…"
                className="w-full bg-transparent text-[12px] outline-none placeholder:text-[var(--wf-text-muted)]"
                style={{ color: 'var(--wf-text)' }}
              />
              {searchQuery && (
                <button
                  type="button"
                  onClick={() => setSearchQuery('')}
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
                >
                  <X className="h-3 w-3" />
                </button>
              </div>
            )}
          </div>

          <div className="min-h-0 flex-1 overflow-y-auto p-2">
            {searching ? (
              <div className="py-8 text-center text-[12px]" style={{ color: 'var(--wf-text-muted)' }}>
                正在并行检索 Vault…
              </div>
            ) : !searchQuery.trim() ? (
              <div className="px-3 py-10 text-center text-[11.5px] leading-relaxed" style={{ color: 'var(--wf-text-muted)' }}>
                输入关键词搜索所有 HTML 正文，自动跳过脚本与样式噪声，并高亮命中片段。
              </div>
            ) : searchResults.length === 0 ? (
              <div className="py-10 text-center text-[12px]" style={{ color: 'var(--wf-text-muted)' }}>
                未找到包含「{searchQuery}」的页面
              </div>
            ) : (
              <div className="space-y-1.5">
                <div className="px-1 text-[10.5px]" style={{ color: 'var(--wf-text-muted)' }}>
                  找到 {searchResults.length} 个匹配页面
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
                      onClick={() => onOpenFile(item.fileInfo.relativePath)}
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
                          className="shrink-0 rounded-full px-1.5 py-0.2 text-[10px] font-medium"
                          style={{ backgroundColor: 'var(--wf-surface)', color: 'var(--wf-text-dim)' }}
                        >
                          {item.matchCount} 处
                        </span>
                      </div>
                      <div className="mt-0.5 truncate text-[10.5px]" style={{ color: 'var(--wf-text-muted)' }}>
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
              <div className="mb-2 flex items-center justify-between px-1">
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
              {vault.tags.map((tag) => {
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
                      <span className="truncate text-[12.5px] font-medium">#{tag.name}</span>
                    </span>
                    <span
                      className="rounded-full px-2 py-0.5 text-[10.5px]"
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
