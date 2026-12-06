import React, { useCallback, useEffect, useRef, useState } from 'react';
import {
  Check,
  Clock,
  Copy,
  ExternalLink,
  FileText,
  FolderInput,
  FolderOpen,
  Hash,
  Link2,
  Loader2,
  Pin,
  Save,
  X,
} from 'lucide-react';
import type { HtmlDocumentMeta, OpenTab, TagEntry } from '../types';
import { postNative } from '../api';

interface MetadataDrawerProps {
  visible: boolean;
  overlay: boolean;
  tab: OpenTab | null;
  allTags: TagEntry[];
  folders: string[];
  onSaveMeta: (path: string, meta: HtmlDocumentMeta, silent?: boolean) => Promise<boolean>;
  onMoveFile: (fromPath: string, targetFolder: string) => Promise<void>;
  onRevealInExplorer: (path: string) => void;
  onCopyPath: (path: string) => void;
  onClose: () => void;
  onDraftsChange: (paths: string[]) => void;
}

type MetadataDraft = {
  title: string;
  sourceUrl: string;
  description: string;
  tags: string[];
  tagInput: string;
  pinned: boolean;
};

function mergeTags(tags: string[], input: string) {
  const merged = new Map(tags.map((tag) => [tag.toLowerCase(), tag]));
  for (const value of input.split(/[,，]/)) {
    const tag = value.trim().replace(/^#+/, '').trim();
    const key = tag.toLowerCase();
    if (tag && !merged.has(key)) merged.set(key, tag);
  }
  return [...merged.values()];
}

export const MetadataDrawer: React.FC<MetadataDrawerProps> = ({
  visible,
  overlay,
  tab,
  allTags,
  folders,
  onSaveMeta,
  onMoveFile,
  onRevealInExplorer,
  onCopyPath,
  onClose,
  onDraftsChange,
}) => {
  const [drafts, setDrafts] = useState(new Map<string, Partial<MetadataDraft>>());
  const [savingPaths, setSavingPaths] = useState(new Set<string>());
  const [justSavedPath, setJustSavedPath] = useState<string | null>(null);
  const [moving, setMoving] = useState(false);

  const draftsRef = useRef(drafts);
  draftsRef.current = drafts;
  const tabRef = useRef(tab);
  tabRef.current = tab;
  const autoSaveTimerRef = useRef<number | undefined>(undefined);
  const savedBadgeTimerRef = useRef<number | undefined>(undefined);

  useEffect(() => {
    onDraftsChange([...drafts.keys()]);
  }, [drafts, onDraftsChange]);

  useEffect(() => {
    return () => {
      if (autoSaveTimerRef.current) window.clearTimeout(autoSaveTimerRef.current);
      if (savedBadgeTimerRef.current) window.clearTimeout(savedBadgeTimerRef.current);
    };
  }, []);

  const persistMeta = useCallback(
    async (
      targetTab: OpenTab,
      overrideDraft?: Partial<MetadataDraft>,
      silent = true
    ) => {
      const { path, meta } = targetTab;
      const currentDraft = overrideDraft ?? draftsRef.current.get(path);
      if (!currentDraft) return;

      const title = currentDraft.title ?? (meta.title || targetTab.title);
      const sourceUrl = currentDraft.sourceUrl ?? meta.sourceUrl ?? '';
      const description = currentDraft.description ?? meta.description ?? '';
      const tags = currentDraft.tags ?? meta.tags;
      const tagInput = currentDraft.tagInput ?? '';
      const pinned = currentDraft.pinned ?? meta.pinned;

      setSavingPaths((current) => new Set(current).add(path));
      try {
        const saved = await onSaveMeta(
          path,
          {
            ...meta,
            title: title.trim() || targetTab.fileName.replace(/\.html?$/i, ''),
            sourceUrl: sourceUrl.trim(),
            description: description.trim(),
            tags: mergeTags(tags, tagInput),
            pinned,
          },
          silent
        );
        if (saved) {
          setDrafts((current) => {
            if (!overrideDraft && current.get(path) !== currentDraft) return current;
            const updated = new Map(current);
            updated.delete(path);
            return updated;
          });
          setJustSavedPath(path);
          if (savedBadgeTimerRef.current) window.clearTimeout(savedBadgeTimerRef.current);
          savedBadgeTimerRef.current = window.setTimeout(() => setJustSavedPath(null), 1800);
        }
      } finally {
        setSavingPaths((current) => {
          const updated = new Set(current);
          updated.delete(path);
          return updated;
        });
      }
    },
    [onSaveMeta]
  );

  // Esc 关闭抽屉
  useEffect(() => {
    if (!visible) return;
    const onEsc = (e: KeyboardEvent) => {
      if (e.key === 'Escape' && overlay) {
        e.preventDefault();
        onClose();
      }
    };
    window.addEventListener('keydown', onEsc);
    return () => window.removeEventListener('keydown', onEsc);
  }, [visible, overlay, onClose]);

  if (!visible || !tab) return null;

  const { path, meta } = tab;
  const draft = drafts.get(path);
  const title = draft?.title ?? (meta.title || tab.title);
  const sourceUrl = draft?.sourceUrl ?? meta.sourceUrl ?? '';
  const description = draft?.description ?? meta.description ?? '';
  const tags = draft?.tags ?? meta.tags;
  const tagInput = draft?.tagInput ?? '';
  const pinned = draft?.pinned ?? meta.pinned;
  const saving = savingPaths.has(path);
  const currentFolder = path.includes('/') ? path.slice(0, path.lastIndexOf('/')) : '';

  const scheduleAutoSave = (targetTab: OpenTab) => {
    if (autoSaveTimerRef.current) window.clearTimeout(autoSaveTimerRef.current);
    autoSaveTimerRef.current = window.setTimeout(() => {
      if (tabRef.current?.path === targetTab.path) {
        void persistMeta(tabRef.current, undefined, true);
      }
    }, 650);
  };

  const updateDraft = (changes: Partial<MetadataDraft>, immediate = false) => {
    const merged: Partial<MetadataDraft> = { ...draftsRef.current.get(path), ...changes };
    setDrafts((current) => new Map(current).set(path, merged));
    if (immediate) {
      if (autoSaveTimerRef.current) window.clearTimeout(autoSaveTimerRef.current);
      void persistMeta(tab, merged, true);
    } else {
      scheduleAutoSave(tab);
    }
  };

  const addTag = (raw: string) => {
    const nextTags = mergeTags(tags, raw);
    updateDraft({ tags: nextTags, tagInput: '' }, true);
  };

  const removeTag = (tag: string) => {
    updateDraft({ tags: tags.filter((existing) => existing !== tag) }, true);
  };

  const suggestions = allTags
    .filter(
      (t) =>
        !tags.some((existing) => existing.toLowerCase() === t.name.toLowerCase()) &&
        (!tagInput.trim() || t.name.toLowerCase().includes(tagInput.trim().toLowerCase()))
    )
    .slice(0, 8);

  const formatSize = (bytes: number) => {
    if (bytes < 1024) return `${bytes} B`;
    if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
    return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
  };

  const formatDate = (iso?: string) => {
    if (!iso) return '—';
    const d = new Date(iso);
    return Number.isNaN(d.getTime()) ? iso : d.toLocaleString('zh-CN', { hour12: false });
  };

  return (
    <aside
      data-metadata-editor
      aria-label="页面属性与整理"
      className={`wf-animate-pop flex h-full w-[312px] max-w-full shrink-0 flex-col border-l ${overlay ? 'wf-popover-shadow absolute inset-y-0 right-0 z-30' : ''}`}
      style={{
        backgroundColor: 'var(--wf-sidebar)',
        borderColor: 'var(--wf-border)',
      }}
    >
      {/* 头部 + 自动保存状态 */}
      <div
        className="flex h-[36px] shrink-0 items-center justify-between border-b px-3"
        style={{ borderColor: 'var(--wf-border)' }}
      >
        <div className="flex items-center gap-2">
          <span className="text-[12px] font-semibold">整理与属性</span>
          {saving ? (
            <span className="inline-flex items-center gap-1 text-[11px]" style={{ color: 'var(--wf-accent)' }}>
              <Loader2 className="h-3 w-3 animate-spin" />
              保存中
            </span>
          ) : justSavedPath === path ? (
            <span className="inline-flex items-center gap-0.5 text-[11px]" style={{ color: 'var(--wf-success)' }}>
              <Check className="h-3 w-3" />
              已自动保存
            </span>
          ) : draft ? (
            <span className="text-[11px]" style={{ color: 'var(--wf-text-muted)' }}>
              即将自动保存…
            </span>
          ) : null}
        </div>
        <button
          type="button"
          onClick={onClose}
          aria-label="关闭属性面板"
          className="flex h-6 w-6 items-center justify-center rounded-md hover:bg-[var(--wf-hover)]"
          style={{ color: 'var(--wf-text-dim)' }}
        >
          <X className="h-3.5 w-3.5" />
        </button>
      </div>

      <div className="min-h-0 flex-1 space-y-4 overflow-y-auto p-3.5">
        {/* 标题 */}
        <div>
          <label className="mb-1.5 block text-[11.5px] font-medium" style={{ color: 'var(--wf-text-dim)' }}>
            页面标题
          </label>
          <input
            value={title}
            onChange={(e) => updateDraft({ title: e.target.value })}
            onBlur={() => {
              if (draftsRef.current.has(path)) void persistMeta(tab, undefined, true);
            }}
            placeholder="显示在文件树与标签页的名称"
            className="w-full rounded-lg border px-2.5 py-1.5 text-[12.5px] outline-none focus:border-[var(--wf-accent)]"
            style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
          />
        </div>

        {/* 快捷归类：置顶 + 移动文件夹 */}
        <div className="space-y-2">
          <div
            className="flex items-center justify-between rounded-lg border px-3 py-2"
            style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)' }}
          >
            <div className="flex items-center gap-2">
              <Pin className="h-3.5 w-3.5 rotate-45" style={{ color: pinned ? 'var(--wf-warning)' : 'var(--wf-text-muted)' }} />
              <span className="text-[12px] font-medium">置顶收藏</span>
            </div>
            <button
              type="button"
              aria-pressed={pinned}
              onClick={() => updateDraft({ pinned: !pinned }, true)}
              className="relative h-5 w-9 rounded-full transition-colors"
              style={{ backgroundColor: pinned ? 'var(--wf-accent)' : 'var(--wf-surface-2)' }}
            >
              <span
                className={`absolute top-0.5 left-0.5 h-4 w-4 rounded-full bg-white shadow transition-transform ${
                  pinned ? 'translate-x-4' : ''
                }`}
              />
            </button>
          </div>

          <div>
            <label className="mb-1 flex items-center gap-1.5 text-[11.5px] font-medium" style={{ color: 'var(--wf-text-dim)' }}>
              <FolderInput className="h-3.5 w-3.5" style={{ color: 'var(--wf-text-muted)' }} />
              所属文件夹（切换即移动）
            </label>
            <select
              value={currentFolder}
              disabled={moving}
              onChange={async (e) => {
                const target = e.target.value;
                if (target === currentFolder) return;
                setMoving(true);
                try {
                  await onMoveFile(path, target);
                } finally {
                  setMoving(false);
                }
              }}
              className="w-full rounded-lg border px-2.5 py-1.5 text-[12px] outline-none focus:border-[var(--wf-accent)] disabled:opacity-60"
              style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
            >
              <option value="">收藏库根目录</option>
              {folders.map((f) => (
                <option key={f} value={f}>{f}</option>
              ))}
            </select>
          </div>
        </div>

        {/* 标签管理（即时保存） */}
        <div>
          <label className="mb-1.5 block text-[11.5px] font-medium" style={{ color: 'var(--wf-text-dim)' }}>
            分类标签（回车或逗号即时添加）
          </label>
          <div
            className="rounded-lg border p-2 focus-within:border-[var(--wf-accent)]"
            style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)' }}
          >
            <div className="flex flex-wrap gap-1.5">
              {tags.map((t) => (
                <span
                  key={t}
                  className="inline-flex items-center gap-1 rounded-full px-2 py-0.5 text-[11.5px] font-medium"
                  style={{ backgroundColor: 'var(--wf-accent-soft)', color: 'var(--wf-accent)' }}
                >
                  <Hash className="h-2.5 w-2.5" />
                  {t}
                  <button
                    type="button"
                    onClick={() => removeTag(t)}
                    aria-label={`移除标签 ${t}`}
                    className="rounded-full p-0.5 hover:bg-black/15"
                  >
                    <X className="h-2.5 w-2.5" />
                  </button>
                </span>
              ))}
              <input
                value={tagInput}
                onChange={(e) => setDrafts((current) => new Map(current).set(path, { ...current.get(path), tagInput: e.target.value }))}
                onKeyDown={(e) => {
                  if (e.nativeEvent.isComposing) return;
                  if (e.key === 'Enter' || e.key === ',' || e.key === '，') {
                    e.preventDefault();
                    if (tagInput.trim()) addTag(tagInput);
                  } else if (e.key === 'Backspace' && !tagInput && tags.length > 0) {
                    removeTag(tags[tags.length - 1]);
                  }
                }}
                onBlur={() => {
                  if (tagInput.trim()) addTag(tagInput);
                }}
                placeholder="输入新标签…"
                className="min-w-[80px] flex-1 bg-transparent py-0.5 text-[12px] outline-none placeholder:text-[var(--wf-text-muted)]"
                style={{ color: 'var(--wf-text)' }}
              />
            </div>
          </div>

          {suggestions.length > 0 && (
            <div className="mt-2 flex flex-wrap gap-1">
              {suggestions.map((s) => (
                <button
                  key={s.name}
                  type="button"
                  onClick={() => addTag(s.name)}
                  className="rounded-full border px-2 py-0.5 text-[11px] transition-colors hover:border-[var(--wf-accent)] hover:text-[var(--wf-accent)]"
                  style={{ borderColor: 'var(--wf-border)', color: 'var(--wf-text-muted)' }}
                >
                  + {s.name}
                </button>
              ))}
            </div>
          )}
        </div>

        {/* 来源 URL */}
        <div>
          <label className="mb-1.5 flex items-center justify-between text-[11.5px] font-medium" style={{ color: 'var(--wf-text-dim)' }}>
            <span>原始网页链接</span>
            {sourceUrl && /^https?:\/\//i.test(sourceUrl) && (
              <button
                type="button"
                onClick={() => postNative({ type: 'open:external-url', url: sourceUrl })}
                className="inline-flex items-center gap-1 text-[11px] hover:underline"
                style={{ color: 'var(--wf-accent)' }}
              >
                访问原网页 <ExternalLink className="h-3 w-3" />
              </button>
            )}
          </label>
          <div
            className="flex items-center gap-1.5 rounded-lg border px-2.5 py-1.5 focus-within:border-[var(--wf-accent)]"
            style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)' }}
          >
            <Link2 className="h-3.5 w-3.5 shrink-0" style={{ color: 'var(--wf-text-muted)' }} />
            <input
              value={sourceUrl}
              onChange={(e) => updateDraft({ sourceUrl: e.target.value })}
              onBlur={() => {
                if (draftsRef.current.has(path)) void persistMeta(tab, undefined, true);
              }}
              placeholder="https://..."
              className="w-full bg-transparent text-[12px] outline-none placeholder:text-[var(--wf-text-muted)]"
              style={{ color: 'var(--wf-text)' }}
            />
          </div>
        </div>

        {/* 备注摘要 */}
        <div>
          <label className="mb-1.5 block text-[11.5px] font-medium" style={{ color: 'var(--wf-text-dim)' }}>
            备注摘要
          </label>
          <textarea
            value={description}
            onChange={(e) => updateDraft({ description: e.target.value })}
            onBlur={() => {
              if (draftsRef.current.has(path)) void persistMeta(tab, undefined, true);
            }}
            rows={3}
            placeholder="记录这篇网页的核心要点或收藏理由…"
            className="w-full resize-none rounded-lg border px-2.5 py-2 text-[12px] leading-relaxed outline-none focus:border-[var(--wf-accent)]"
            style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
          />
        </div>

        {/* 文件元信息只读卡片 */}
        <div
          className="space-y-1.5 rounded-lg border p-2.5 text-[11px]"
          style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)', color: 'var(--wf-text-muted)' }}
        >
          <div className="flex items-center gap-1.5 truncate">
            <FileText className="h-3 w-3 shrink-0" />
            <span className="truncate font-mono" title={tab.path}>{tab.path}</span>
          </div>
          <div className="flex items-center justify-between">
            <span>文件大小</span>
            <span className="font-mono">{formatSize(tab.sizeBytes)}</span>
          </div>
          <div className="flex items-center justify-between">
            <span className="flex items-center gap-1"><Clock className="h-3 w-3" /> 创建</span>
            <span>{formatDate(tab.meta.created)}</span>
          </div>
          <div className="flex items-center justify-between">
            <span className="flex items-center gap-1"><Clock className="h-3 w-3" /> 修改</span>
            <span>{formatDate(tab.meta.modified)}</span>
          </div>
        </div>
      </div>

      {/* 底部快捷动作 + 隐藏/按需手动保存 */}
      <div className="flex items-center gap-1.5 border-t p-2.5" style={{ borderColor: 'var(--wf-border)' }}>
        <button
          type="button"
          onClick={() => onRevealInExplorer(path)}
          className="flex h-8 flex-1 items-center justify-center gap-1.5 rounded-lg border text-[12px] transition-colors hover:bg-[var(--wf-hover)]"
          style={{ borderColor: 'var(--wf-border)', color: 'var(--wf-text-dim)' }}
        >
          <FolderOpen className="h-3.5 w-3.5" />
          所在位置
        </button>
        <button
          type="button"
          onClick={() => onCopyPath(path)}
          className="flex h-8 flex-1 items-center justify-center gap-1.5 rounded-lg border text-[12px] transition-colors hover:bg-[var(--wf-hover)]"
          style={{ borderColor: 'var(--wf-border)', color: 'var(--wf-text-dim)' }}
        >
          <Copy className="h-3.5 w-3.5" />
          复制路径
        </button>
        {draft && (
          <button
            type="button"
            data-save-properties
            disabled={saving}
            onClick={() => void persistMeta(tab, undefined, false)}
            title="立即保存属性 (Ctrl+S)"
            className="flex h-8 shrink-0 items-center justify-center gap-1 rounded-lg px-2.5 text-[12px] font-semibold transition-opacity hover:opacity-90 disabled:opacity-50"
            style={{ backgroundColor: 'var(--wf-accent)', color: 'var(--wf-accent-fg)' }}
          >
            <Save className="h-3.5 w-3.5" />
            保存
          </button>
        )}
      </div>
    </aside>
  );
};
