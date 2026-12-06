import React, { useEffect, useMemo, useRef, useState } from 'react';
import {
  AlertTriangle,
  CheckCircle2,
  FileCode2,
  FilePlus2,
  FolderPlus,
  Globe,
  Info,
  Loader2,
  Palette,
  Search,
  Sparkles,
  Terminal,
  Trash2,
  X,
  XCircle,
} from 'lucide-react';
import type { TemplateDescriptor, ToastItem, VaultFileInfo } from '../types';
import { THEMES } from '../themes';

// ═══════════════════════════════════════════════
// 1. Spotlight Command Palette (Ctrl+K / Ctrl+P)
// ═══════════════════════════════════════════════

export interface PaletteCommand {
  id: string;
  label: string;
  subtitle?: string;
  shortcut?: string;
  category: 'file' | 'action' | 'theme';
  run: () => void;
}

interface CommandPaletteProps {
  open: boolean;
  files: VaultFileInfo[];
  recentFiles?: string[];
  actions: PaletteCommand[];
  onOpenFile: (path: string) => void;
  onSearchContent?: (query: string) => void;
  onSelectTheme: (themeId: string) => void;
  onClose: () => void;
}

export const CommandPalette: React.FC<CommandPaletteProps> = ({
  open,
  files,
  recentFiles = [],
  actions,
  onOpenFile,
  onSearchContent,
  onSelectTheme,
  onClose,
}) => {
  const [query, setQuery] = useState('');
  const [selectedIdx, setSelectedIdx] = useState(0);
  const inputRef = useRef<HTMLInputElement>(null);
  const listRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (open) {
      setQuery('');
      setSelectedIdx(0);
      requestAnimationFrame(() => inputRef.current?.focus());
    }
  }, [open]);

  const items = useMemo<PaletteCommand[]>(() => {
    const q = query.trim().toLowerCase();
    const isCommandMode = q.startsWith('>');
    const rawTerm = isCommandMode ? q.slice(1).trim() : q;
    const tokens = rawTerm ? rawTerm.split(/\s+/).filter(Boolean) : [];
    const matchAll = (haystack: string) => tokens.every((tk) => haystack.includes(tk));

    const recentRank = new Map<string, number>();
    recentFiles.forEach((p, idx) => recentRank.set(p, idx));

    const fileCmds: PaletteCommand[] = isCommandMode
      ? []
      : files
          .filter((f) => {
            if (tokens.length === 0) return true;
            const hay = `${f.title || ''} ${f.fileName} ${f.relativePath} ${f.tags.join(' ')}`.toLowerCase();
            return matchAll(hay);
          })
          .sort((a, b) => {
            const ra = recentRank.has(a.relativePath) ? recentRank.get(a.relativePath)! : 9999;
            const rb = recentRank.has(b.relativePath) ? recentRank.get(b.relativePath)! : 9999;
            if (ra !== rb) return ra - rb;
            if (a.pinned !== b.pinned) return a.pinned ? -1 : 1;
            return (b.lastModified || '').localeCompare(a.lastModified || '');
          })
          .slice(0, 18)
          .map((f) => ({
            id: `file:${f.relativePath}`,
            label: f.title || f.fileName,
            subtitle: f.tags.length > 0 ? `${f.relativePath} · #${f.tags.slice(0, 3).join(' #')}` : f.relativePath,
            category: 'file',
            run: () => onOpenFile(f.relativePath),
          }));

    const actionCmds = actions.filter((a) => {
      if (tokens.length === 0) return true;
      const hay = `${a.label} ${a.subtitle || ''} ${a.shortcut || ''}`.toLowerCase();
      return matchAll(hay);
    });

    const themeCmds: PaletteCommand[] = tokens.length > 0
      ? THEMES.filter((t) => {
          const hay = `${t.name} ${t.subtitle} 主题 theme 配色`.toLowerCase();
          return matchAll(hay);
        }).map((t) => ({
          id: `theme:${t.id}`,
          label: `切换主题：${t.name}`,
          subtitle: t.subtitle,
          category: 'theme',
          run: () => onSelectTheme(t.id),
        }))
      : [];

    return [...fileCmds, ...actionCmds, ...themeCmds].slice(0, 30);
  }, [query, files, recentFiles, actions, onOpenFile, onSelectTheme]);

  useEffect(() => {
    setSelectedIdx(0);
  }, [query]);

  useEffect(() => {
    if (!open) return;
    const el = listRef.current?.querySelector<HTMLElement>(`[data-palette-idx="${selectedIdx}"]`);
    el?.scrollIntoView({ block: 'nearest' });
  }, [selectedIdx, open]);

  if (!open) return null;

  const execute = (cmd?: PaletteCommand) => {
    if (!cmd) return;
    onClose();
    cmd.run();
  };

  const term = query.trim();
  const canSearchContent = Boolean(onSearchContent && term && !term.startsWith('>'));
  const searchContent = () => {
    onClose();
    onSearchContent?.(term);
  };

  return (
    <div
      className="fixed inset-0 z-50 flex items-start justify-center bg-black/50 pt-[12vh] backdrop-blur-xs"
      onMouseDown={(e) => {
        if (e.target === e.currentTarget) onClose();
      }}
    >
      <div
        className="wf-animate-pop flex w-[580px] max-w-[92vw] flex-col overflow-hidden rounded-2xl border shadow-2xl"
        style={{
          backgroundColor: 'var(--wf-surface)',
          borderColor: 'var(--wf-border-strong)',
        }}
      >
        <div className="flex items-center gap-2.5 border-b px-4 py-3" style={{ borderColor: 'var(--wf-border)' }}>
          <Search className="h-4 w-4 shrink-0" style={{ color: 'var(--wf-accent)' }} />
          <input
            ref={inputRef}
            value={query}
            onChange={(e) => setQuery(e.target.value)}
            onKeyDown={(e) => {
              if (e.nativeEvent.isComposing) return;
              if (e.key === 'Escape') {
                onClose();
              } else if (e.key === 'ArrowDown') {
                e.preventDefault();
                setSelectedIdx((i) => Math.min(i + 1, Math.max(0, items.length - 1)));
              } else if (e.key === 'ArrowUp') {
                e.preventDefault();
                setSelectedIdx((i) => Math.max(i - 1, 0));
              } else if (e.key === 'Enter') {
                e.preventDefault();
                if (items.length > 0) execute(items[selectedIdx]);
                else if (canSearchContent) searchContent();
              }
            }}
            aria-label="快速打开页面或命令"
            placeholder="输入页面名称或命令，键入 > 仅查找命令…"
            className="w-full bg-transparent text-[13.5px] outline-none placeholder:text-[var(--wf-text-muted)]"
            style={{ color: 'var(--wf-text)' }}
          />
          <kbd className="rounded px-1.5 py-0.5 text-[10px]" style={{ backgroundColor: 'var(--wf-bg)', color: 'var(--wf-text-muted)' }}>
            ESC
          </kbd>
        </div>

        <div ref={listRef} className="max-h-[380px] overflow-y-auto p-1.5">
          {items.length === 0 ? (
            <div className="py-10 text-center text-[12px]" style={{ color: 'var(--wf-text-muted)' }}>
              <p>没有找到匹配的页面或命令</p>
              {canSearchContent && (
                <button
                  type="button"
                  onClick={searchContent}
                  className="mt-2 rounded-md border px-2.5 py-1.5 hover:bg-[var(--wf-hover)]"
                  style={{ borderColor: 'var(--wf-border-strong)', color: 'var(--wf-accent)' }}
                >
                  转到全文搜索
                </button>
              )}
            </div>
          ) : (
            items.map((item, idx) => {
              const active = idx === selectedIdx;
              return (
                <button
                  key={item.id}
                  data-palette-idx={idx}
                  type="button"
                  onMouseEnter={() => setSelectedIdx(idx)}
                  onClick={() => execute(item)}
                  className="flex w-full items-center gap-2.5 rounded-lg px-3 py-2 text-left transition-colors"
                  style={{
                    backgroundColor: active ? 'var(--wf-accent-soft)' : 'transparent',
                    color: active ? 'var(--wf-accent)' : 'var(--wf-text)',
                  }}
                >
                  {item.category === 'file' ? (
                    <FileCode2 className="h-4 w-4 shrink-0 opacity-80" />
                  ) : item.category === 'theme' ? (
                    <Palette className="h-4 w-4 shrink-0 opacity-80" />
                  ) : (
                    <Sparkles className="h-4 w-4 shrink-0 opacity-80" />
                  )}
                  <div className="min-w-0 flex-1">
                    <div className="truncate text-[12.5px] font-medium">{item.label}</div>
                    {item.subtitle && (
                      <div className="truncate text-[11px]" style={{ color: 'var(--wf-text-muted)' }}>
                        {item.subtitle}
                      </div>
                    )}
                  </div>
                  {item.shortcut && (
                    <kbd
                      className="shrink-0 rounded px-1.5 py-0.5 text-[11px]"
                      style={{ backgroundColor: 'var(--wf-bg)', color: 'var(--wf-text-dim)' }}
                    >
                      {item.shortcut}
                    </kbd>
                  )}
                </button>
              );
            })
          )}
        </div>
      </div>
    </div>
  );
};

// ═══════════════════════════════════════════════
// 2. New File Modal (with Template Picker)
// ═══════════════════════════════════════════════

interface NewFileModalProps {
  open: boolean;
  defaultFolder: string;
  folders: string[];
  templates: TemplateDescriptor[];
  onSubmit: (payload: { folder: string; fileName: string; title: string; templateId: string }) => Promise<void>;
  onClose: () => void;
}

export const NewFileModal: React.FC<NewFileModalProps> = ({
  open,
  defaultFolder,
  folders,
  templates,
  onSubmit,
  onClose,
}) => {
  const [fileName, setFileName] = useState('');
  const [folder, setFolder] = useState(defaultFolder);
  const [templateId, setTemplateId] = useState(templates[0]?.id || 'builtin:article');
  const [submitting, setSubmitting] = useState(false);
  const inputRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    if (open) {
      setFileName('');
      setFolder(defaultFolder);
      setTemplateId(templates[0]?.id || 'builtin:article');
      requestAnimationFrame(() => inputRef.current?.focus());
    }
  }, [open, defaultFolder, templates]);

  useEffect(() => {
    if (!open) return;
    const onEsc = (e: KeyboardEvent) => {
      if (e.key === 'Escape') { e.preventDefault(); onClose(); }
    };
    window.addEventListener('keydown', onEsc);
    return () => window.removeEventListener('keydown', onEsc);
  }, [open, onClose]);

  if (!open) return null;

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    const name = fileName.trim();
    if (!name) return;
    setSubmitting(true);
    try {
      await onSubmit({ folder, fileName: name, title: name.replace(/\.html?$/i, ''), templateId });
      onClose();
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/55 p-4 backdrop-blur-xs" onMouseDown={(e) => e.target === e.currentTarget && onClose()}>
      <form
        onSubmit={(e) => void handleSubmit(e)}
        className="wf-animate-pop w-[460px] max-w-[92vw] overflow-hidden rounded-2xl border shadow-2xl"
        style={{ backgroundColor: 'var(--wf-surface)', borderColor: 'var(--wf-border-strong)' }}
      >
        <div className="flex items-center justify-between border-b px-4 py-3" style={{ borderColor: 'var(--wf-border)' }}>
          <span className="flex items-center gap-2 font-semibold">
            <FilePlus2 className="h-4 w-4" style={{ color: 'var(--wf-accent)' }} />
            新建 HTML 页面
          </span>
          <button type="button" onClick={onClose} className="rounded p-1 hover:bg-[var(--wf-hover)]" style={{ color: 'var(--wf-text-dim)' }}>
            <X className="h-4 w-4" />
          </button>
        </div>

        <div className="space-y-4 p-4">
          <div>
            <label className="mb-1.5 block text-[11.5px] font-medium" style={{ color: 'var(--wf-text-dim)' }}>页面名称（自动补全 .html）</label>
            <input
              ref={inputRef}
              value={fileName}
              onChange={(e) => setFileName(e.target.value)}
              placeholder="例如：读书笔记、项目仪表盘"
              className="w-full rounded-lg border px-3 py-2 text-[13px] outline-none focus:border-[var(--wf-accent)]"
              style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
            />
          </div>

          <div>
            <label className="mb-1.5 block text-[11.5px] font-medium" style={{ color: 'var(--wf-text-dim)' }}>保存目录</label>
            <select
              value={folder}
              onChange={(e) => setFolder(e.target.value)}
              className="w-full rounded-lg border px-3 py-2 text-[12.5px] outline-none focus:border-[var(--wf-accent)]"
              style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
            >
              <option value="">Vault 根目录</option>
              {folders.map((f) => (
                <option key={f} value={f}>{f}</option>
              ))}
            </select>
          </div>

          <div>
            <label className="mb-1.5 block text-[11.5px] font-medium" style={{ color: 'var(--wf-text-dim)' }}>选择模板</label>
            <div className="grid grid-cols-2 gap-2">
              {templates.map((tpl) => {
                const selected = templateId === tpl.id;
                return (
                  <button
                    key={tpl.id}
                    type="button"
                    onClick={() => setTemplateId(tpl.id)}
                    className="rounded-xl border p-2.5 text-left transition-all"
                    style={{
                      backgroundColor: selected ? 'var(--wf-accent-soft)' : 'var(--wf-bg)',
                      borderColor: selected ? 'var(--wf-accent)' : 'var(--wf-border)',
                    }}
                  >
                    <div className="text-[12px] font-semibold" style={{ color: selected ? 'var(--wf-accent)' : 'var(--wf-text)' }}>
                      {tpl.name}
                    </div>
                    <div className="mt-0.5 text-[10.5px]" style={{ color: 'var(--wf-text-muted)' }}>
                      {tpl.description}
                    </div>
                  </button>
                );
              })}
            </div>
          </div>
        </div>

        <div className="flex justify-end gap-2 border-t px-4 py-3" style={{ borderColor: 'var(--wf-border)', backgroundColor: 'var(--wf-sidebar)' }}>
          <button type="button" onClick={onClose} className="rounded-lg border px-3.5 py-1.5 text-[12px] hover:bg-[var(--wf-hover)]" style={{ borderColor: 'var(--wf-border)' }}>
            取消
          </button>
          <button
            type="submit"
            disabled={submitting || !fileName.trim()}
            className="rounded-lg px-4 py-1.5 text-[12px] font-semibold disabled:opacity-40"
            style={{ backgroundColor: 'var(--wf-accent)', color: 'var(--wf-accent-fg)' }}
          >
            {submitting ? '创建中…' : '创建并打开'}
          </button>
        </div>
      </form>
    </div>
  );
};

// ═══════════════════════════════════════════════
// 3. New Folder Modal
// ═══════════════════════════════════════════════

interface NewFolderModalProps {
  open: boolean;
  defaultParent: string;
  folders: string[];
  onSubmit: (fullRelPath: string) => Promise<void>;
  onClose: () => void;
}

export const NewFolderModal: React.FC<NewFolderModalProps> = ({
  open,
  defaultParent,
  folders,
  onSubmit,
  onClose,
}) => {
  const [name, setName] = useState('');
  const [parent, setParent] = useState(defaultParent);
  const inputRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    if (open) {
      setName('');
      setParent(defaultParent);
      requestAnimationFrame(() => inputRef.current?.focus());
    }
  }, [open, defaultParent]);

  useEffect(() => {
    if (!open) return;
    const onEsc = (e: KeyboardEvent) => {
      if (e.key === 'Escape') { e.preventDefault(); onClose(); }
    };
    window.addEventListener('keydown', onEsc);
    return () => window.removeEventListener('keydown', onEsc);
  }, [open, onClose]);

  if (!open) return null;

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    const trimmed = name.trim();
    if (!trimmed) return;
    const path = parent ? `${parent}/${trimmed}` : trimmed;
    await onSubmit(path);
    onClose();
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/55 p-4 backdrop-blur-xs" onMouseDown={(e) => e.target === e.currentTarget && onClose()}>
      <form
        onSubmit={(e) => void handleSubmit(e)}
        className="wf-animate-pop w-[400px] max-w-[92vw] overflow-hidden rounded-2xl border shadow-2xl"
        style={{ backgroundColor: 'var(--wf-surface)', borderColor: 'var(--wf-border-strong)' }}
      >
        <div className="flex items-center justify-between border-b px-4 py-3" style={{ borderColor: 'var(--wf-border)' }}>
          <span className="flex items-center gap-2 font-semibold">
            <FolderPlus className="h-4 w-4" style={{ color: 'var(--wf-accent)' }} />
            新建文件夹
          </span>
          <button type="button" onClick={onClose} className="rounded p-1 hover:bg-[var(--wf-hover)]" style={{ color: 'var(--wf-text-dim)' }}>
            <X className="h-4 w-4" />
          </button>
        </div>

        <div className="space-y-3.5 p-4">
          <div>
            <label className="mb-1.5 block text-[11.5px] font-medium" style={{ color: 'var(--wf-text-dim)' }}>文件夹名称</label>
            <input
              ref={inputRef}
              value={name}
              onChange={(e) => setName(e.target.value)}
              placeholder="例如：技术文章、收藏资料"
              className="w-full rounded-lg border px-3 py-2 text-[13px] outline-none focus:border-[var(--wf-accent)]"
              style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
            />
          </div>

          <div>
            <label className="mb-1.5 block text-[11.5px] font-medium" style={{ color: 'var(--wf-text-dim)' }}>父目录</label>
            <select
              value={parent}
              onChange={(e) => setParent(e.target.value)}
              className="w-full rounded-lg border px-3 py-2 text-[12.5px] outline-none focus:border-[var(--wf-accent)]"
              style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
            >
              <option value="">Vault 根目录</option>
              {folders.map((f) => (
                <option key={f} value={f}>{f}</option>
              ))}
            </select>
          </div>
        </div>

        <div className="flex justify-end gap-2 border-t px-4 py-3" style={{ borderColor: 'var(--wf-border)', backgroundColor: 'var(--wf-sidebar)' }}>
          <button type="button" onClick={onClose} className="rounded-lg border px-3.5 py-1.5 text-[12px] hover:bg-[var(--wf-hover)]" style={{ borderColor: 'var(--wf-border)' }}>
            取消
          </button>
          <button
            type="submit"
            disabled={!name.trim()}
            className="rounded-lg px-4 py-1.5 text-[12px] font-semibold disabled:opacity-40"
            style={{ backgroundColor: 'var(--wf-accent)', color: 'var(--wf-accent-fg)' }}
          >
            创建文件夹
          </button>
        </div>
      </form>
    </div>
  );
};

// ═══════════════════════════════════════════════
// 4. Scrape URL Modal
// ═══════════════════════════════════════════════

interface ScrapeModalProps {
  open: boolean;
  defaultFolder: string;
  folders: string[];
  onSubmit: (payload: { url: string; folder: string; title?: string; tags: string[] }, signal?: AbortSignal) => Promise<void>;
  onClose: () => void;
}

export const ScrapeModal: React.FC<ScrapeModalProps> = ({
  open,
  defaultFolder,
  folders,
  onSubmit,
  onClose,
}) => {
  const [url, setUrl] = useState('');
  const [folder, setFolder] = useState(defaultFolder);
  const [title, setTitle] = useState('');
  const [tagsRaw, setTagsRaw] = useState('');
  const [loading, setLoading] = useState(false);
  const inputRef = useRef<HTMLInputElement>(null);
  const requestRef = useRef<AbortController | null>(null);

  useEffect(() => {
    if (open) {
      setUrl('');
      setFolder(defaultFolder);
      setTitle('');
      setTagsRaw('');
      setLoading(false);
      requestAnimationFrame(() => inputRef.current?.focus());
    }
    return () => {
      requestRef.current?.abort();
      requestRef.current = null;
    };
  }, [open, defaultFolder]);

  useEffect(() => {
    if (!open) return;
    const onEsc = (e: KeyboardEvent) => {
      if (e.key === 'Escape' && !loading) { e.preventDefault(); onClose(); }
    };
    window.addEventListener('keydown', onEsc);
    return () => window.removeEventListener('keydown', onEsc);
  }, [open, loading, onClose]);

  if (!open) return null;

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!url.trim() || requestRef.current) return;
    const controller = new AbortController();
    requestRef.current = controller;
    setLoading(true);
    try {
      const tags = tagsRaw
        .split(/[,，\s]+/)
        .map((s) => s.trim())
        .filter(Boolean);
      await onSubmit({ url: url.trim(), folder, title: title.trim() || undefined, tags }, controller.signal);
      if (!controller.signal.aborted) onClose();
    } catch {
      // App reports the failure and the form retains the entered options.
    } finally {
      if (requestRef.current === controller) {
        requestRef.current = null;
        setLoading(false);
      }
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/55 p-4 backdrop-blur-xs" onMouseDown={(e) => !loading && e.target === e.currentTarget && onClose()}>
      <form
        aria-busy={loading}
        onSubmit={(e) => void handleSubmit(e)}
        className="wf-animate-pop w-[480px] max-w-[92vw] overflow-hidden rounded-2xl border shadow-2xl"
        style={{ backgroundColor: 'var(--wf-surface)', borderColor: 'var(--wf-border-strong)' }}
      >
        <div className="flex items-center justify-between border-b px-4 py-3" style={{ borderColor: 'var(--wf-border)' }}>
          <span className="flex items-center gap-2 font-semibold">
            <Globe className="h-4 w-4" style={{ color: 'var(--wf-accent)' }} />
            抓取网页
          </span>
          <button type="button" aria-label="关闭抓取窗口" onClick={onClose} className="rounded p-1 hover:bg-[var(--wf-hover)]" style={{ color: 'var(--wf-text-dim)' }}>
            <X className="h-4 w-4" />
          </button>
        </div>

        <div className="space-y-3.5 p-4">
          <div>
            <label className="mb-1.5 block text-[12px] font-medium" style={{ color: 'var(--wf-text-dim)' }}>网页地址</label>
            <input
              ref={inputRef}
              value={url}
              onChange={(e) => setUrl(e.target.value)}
              type="url"
              disabled={loading}
              placeholder="https://example.com/article"
              className="w-full rounded-lg border px-3 py-2 text-[13px] outline-none focus:border-[var(--wf-accent)]"
              style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
            />
          </div>

          <div className="grid grid-cols-2 gap-3">
            <div>
              <label className="mb-1.5 block text-[12px] font-medium" style={{ color: 'var(--wf-text-dim)' }}>保存目录</label>
              <select
                value={folder}
                disabled={loading}
                onChange={(e) => setFolder(e.target.value)}
                className="w-full rounded-lg border px-2.5 py-2 text-[12px] outline-none focus:border-[var(--wf-accent)]"
                style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
              >
                <option value="">Vault 根目录</option>
                {folders.map((f) => (
                  <option key={f} value={f}>{f}</option>
                ))}
              </select>
            </div>
            <div>
              <label className="mb-1.5 block text-[12px] font-medium" style={{ color: 'var(--wf-text-dim)' }}>自定义标题（可选）</label>
              <input
                value={title}
                disabled={loading}
                onChange={(e) => setTitle(e.target.value)}
                placeholder="留空自动提取"
                className="w-full rounded-lg border px-2.5 py-2 text-[12px] outline-none focus:border-[var(--wf-accent)]"
                style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
              />
            </div>
          </div>

          <div>
            <label className="mb-1.5 block text-[12px] font-medium" style={{ color: 'var(--wf-text-dim)' }}>标签（逗号或空格分隔，可选）</label>
            <input
              value={tagsRaw}
              disabled={loading}
              onChange={(e) => setTagsRaw(e.target.value)}
              placeholder="例如：水利, 科普, 参考资料"
              className="w-full rounded-lg border px-3 py-2 text-[12px] outline-none focus:border-[var(--wf-accent)]"
              style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
            />
          </div>

          <p className="text-[12px] leading-relaxed" style={{ color: 'var(--wf-text-muted)' }}>
            {loading ? '正在下载页面和资源，完成后将保存为 HTML。' : '公开网页可保存为离线 HTML。需要登录的网页可通过浏览器扩展保存。'}
          </p>
        </div>

        <div className="flex justify-end gap-2 border-t px-4 py-3" style={{ borderColor: 'var(--wf-border)', backgroundColor: 'var(--wf-sidebar)' }}>
          <button
            type="button"
            onClick={loading ? () => requestRef.current?.abort() : onClose}
            className="rounded-lg border px-3.5 py-1.5 text-[12px] hover:bg-[var(--wf-hover)]"
            style={{ borderColor: 'var(--wf-border-strong)' }}
          >
            {loading ? '取消抓取' : '取消'}
          </button>
          <button
            type="submit"
            disabled={loading || !url.trim()}
            className="flex items-center gap-1.5 rounded-lg px-4 py-1.5 text-[12px] font-semibold disabled:opacity-40"
            style={{ backgroundColor: 'var(--wf-accent)', color: 'var(--wf-accent-fg)' }}
          >
            {loading && <Loader2 className="h-3.5 w-3.5 animate-spin" />}
            {loading ? '正在抓取…' : '开始抓取'}
          </button>
        </div>
      </form>
    </div>
  );
};

// ═══════════════════════════════════════════════
// 5. Generic Confirm / Unsaved Changes Dialog
// ═══════════════════════════════════════════════

export interface ConfirmDialogState {
  title: string;
  message: string;
  items?: string[];
  danger?: boolean;
  primaryLabel: string;
  secondaryLabel?: string;
  onPrimary: () => void | Promise<void>;
  onSecondary?: () => void | Promise<void>;
}

export const ConfirmModal: React.FC<{
  state: ConfirmDialogState | null;
  onClose: () => void;
}> = ({ state, onClose }) => {
  useEffect(() => {
    if (!state) return;
    const onEsc = (e: KeyboardEvent) => {
      if (e.key === 'Escape') { e.preventDefault(); onClose(); }
    };
    window.addEventListener('keydown', onEsc);
    return () => window.removeEventListener('keydown', onEsc);
  }, [state, onClose]);

  if (!state) return null;

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/55 p-4 backdrop-blur-xs" onMouseDown={(e) => e.target === e.currentTarget && onClose()}>
      <div
        className="wf-animate-pop w-[420px] max-w-[92vw] overflow-hidden rounded-2xl border shadow-2xl"
        style={{ backgroundColor: 'var(--wf-surface)', borderColor: 'var(--wf-border-strong)' }}
      >
        <div className="p-5">
          <div className="flex items-start gap-3">
            <div
              className="flex h-9 w-9 shrink-0 items-center justify-center rounded-xl"
              style={{
                backgroundColor: state.danger
                  ? 'color-mix(in srgb, var(--wf-error) 16%, transparent)'
                  : 'color-mix(in srgb, var(--wf-warning) 16%, transparent)',
                color: state.danger ? 'var(--wf-error)' : 'var(--wf-warning)',
              }}
            >
              {state.danger ? <Trash2 className="h-4.5 w-4.5" /> : <AlertTriangle className="h-4.5 w-4.5" />}
            </div>
            <div className="min-w-0 flex-1">
              <h3 className="text-[14px] font-semibold">{state.title}</h3>
              <p className="mt-1 text-[12.5px] leading-relaxed" style={{ color: 'var(--wf-text-dim)' }}>
                {state.message}
              </p>
              {state.items && state.items.length > 0 && (
                <ul
                  className="mt-2.5 max-h-32 space-y-1 overflow-y-auto rounded-lg border p-2 text-[11.5px]"
                  style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)' }}
                >
                  {state.items.map((it) => (
                    <li key={it} className="truncate font-mono">• {it}</li>
                  ))}
                </ul>
              )}
            </div>
          </div>
        </div>

        <div className="flex justify-end gap-2 border-t px-4 py-3" style={{ borderColor: 'var(--wf-border)', backgroundColor: 'var(--wf-sidebar)' }}>
          <button
            type="button"
            onClick={onClose}
            className="rounded-lg border px-3.5 py-1.5 text-[12px] hover:bg-[var(--wf-hover)]"
            style={{ borderColor: 'var(--wf-border)' }}
          >
            取消
          </button>
          {state.secondaryLabel && state.onSecondary && (
            <button
              type="button"
              onClick={async () => {
                const fn = state.onSecondary!;
                onClose();
                await fn();
              }}
              className="rounded-lg border px-3.5 py-1.5 text-[12px] font-medium hover:bg-[var(--wf-hover)]"
              style={{ borderColor: 'var(--wf-border-strong)', color: 'var(--wf-text)' }}
            >
              {state.secondaryLabel}
            </button>
          )}
          <button
            type="button"
            onClick={async () => {
              const fn = state.onPrimary;
              onClose();
              await fn();
            }}
            className="rounded-lg px-4 py-1.5 text-[12px] font-semibold"
            style={{
              backgroundColor: state.danger ? 'var(--wf-error)' : 'var(--wf-accent)',
              color: state.danger ? 'var(--wf-error-fg)' : 'var(--wf-accent-fg)',
            }}
          >
            {state.primaryLabel}
          </button>
        </div>
      </div>
    </div>
  );
};

// ═══════════════════════════════════════════════
// 6. Toast Notification Stack
// ═══════════════════════════════════════════════

export const ToastStack: React.FC<{
  toasts: ToastItem[];
  onDismiss: (id: string) => void;
}> = ({ toasts, onDismiss }) => {
  if (toasts.length === 0) return null;

  return (
    <div className="pointer-events-none fixed right-4 bottom-9 z-50 flex flex-col gap-2">
      {toasts.map((t) => {
        const color =
          t.kind === 'success'
            ? 'var(--wf-success)'
            : t.kind === 'error'
            ? 'var(--wf-error)'
            : t.kind === 'warning'
            ? 'var(--wf-warning)'
            : 'var(--wf-accent)';
        const Icon =
          t.kind === 'success'
            ? CheckCircle2
            : t.kind === 'error'
            ? XCircle
            : t.kind === 'warning'
            ? AlertTriangle
            : Info;

        return (
          <div
            key={t.id}
            className="wf-animate-toast pointer-events-auto flex max-w-[360px] items-start gap-2.5 rounded-xl border px-3.5 py-2.5 shadow-2xl backdrop-blur-md"
            style={{
              backgroundColor: 'var(--wf-surface)',
              borderColor: 'var(--wf-border-strong)',
            }}
          >
            <Icon className="mt-0.5 h-4 w-4 shrink-0" style={{ color }} />
            <div className="min-w-0 flex-1">
              <div className="text-[12.5px] font-medium" style={{ color: 'var(--wf-text)' }}>
                {t.title}
              </div>
              {t.detail && (
                <div className="mt-0.5 text-[11px] leading-snug" style={{ color: 'var(--wf-text-dim)' }}>
                  {t.detail}
                </div>
              )}
            </div>
            <button
              type="button"
              onClick={() => onDismiss(t.id)}
              className="rounded p-0.5 hover:bg-[var(--wf-hover)]"
              style={{ color: 'var(--wf-text-muted)' }}
            >
              <X className="h-3.5 w-3.5" />
            </button>
          </div>
        );
      })}
    </div>
  );
};
