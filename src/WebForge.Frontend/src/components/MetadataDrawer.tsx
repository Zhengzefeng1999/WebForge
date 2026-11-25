import React, { useEffect, useState } from 'react';
import { ExternalLink, Hash, Pin, Save, X, Clock, FileText, Link2 } from 'lucide-react';
import type { HtmlDocumentMeta, OpenTab, TagEntry } from '../types';
import { postNative } from '../api';

interface MetadataDrawerProps {
  visible: boolean;
  tab: OpenTab | null;
  allTags: TagEntry[];
  onSaveMeta: (path: string, meta: HtmlDocumentMeta) => Promise<void>;
  onClose: () => void;
}

export const MetadataDrawer: React.FC<MetadataDrawerProps> = ({
  visible,
  tab,
  allTags,
  onSaveMeta,
  onClose,
}) => {
  const [title, setTitle] = useState('');
  const [sourceUrl, setSourceUrl] = useState('');
  const [description, setDescription] = useState('');
  const [tags, setTags] = useState<string[]>([]);
  const [tagInput, setTagInput] = useState('');
  const [pinned, setPinned] = useState(false);
  const [saving, setSaving] = useState(false);

  useEffect(() => {
    if (!tab) return;
    setTitle(tab.meta.title || tab.title);
    setSourceUrl(tab.meta.sourceUrl || '');
    setDescription(tab.meta.description || '');
    setTags(tab.meta.tags || []);
    setPinned(Boolean(tab.meta.pinned));
    setTagInput('');
  }, [tab?.path, tab?.meta]);

  if (!visible || !tab) return null;

  const addTag = (raw: string) => {
    const clean = raw.trim().replace(/^#/, '');
    if (!clean) return;
    if (!tags.some((t) => t.toLowerCase() === clean.toLowerCase())) {
      setTags((prev) => [...prev, clean]);
    }
    setTagInput('');
  };

  const removeTag = (t: string) => setTags((prev) => prev.filter((x) => x !== t));

  const suggestions = allTags
    .filter(
      (t) =>
        !tags.some((existing) => existing.toLowerCase() === t.name.toLowerCase()) &&
        (!tagInput.trim() || t.name.toLowerCase().includes(tagInput.trim().toLowerCase()))
    )
    .slice(0, 8);

  const handleSave = async () => {
    setSaving(true);
    try {
      await onSaveMeta(tab.path, {
        ...tab.meta,
        title: title.trim() || tab.fileName.replace(/\.html?$/i, ''),
        sourceUrl: sourceUrl.trim(),
        description: description.trim(),
        tags,
        pinned,
      });
    } finally {
      setSaving(false);
    }
  };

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
      className="wf-animate-pop flex h-full w-[300px] shrink-0 flex-col border-l"
      style={{
        backgroundColor: 'var(--wf-sidebar)',
        borderColor: 'var(--wf-border)',
      }}
    >
      <div
        className="flex h-[36px] shrink-0 items-center justify-between border-b px-3"
        style={{ borderColor: 'var(--wf-border)' }}
      >
        <span className="text-[12px] font-semibold">页面属性与标签</span>
        <button
          type="button"
          onClick={onClose}
          className="flex h-6 w-6 items-center justify-center rounded-md hover:bg-[var(--wf-hover)]"
          style={{ color: 'var(--wf-text-dim)' }}
        >
          <X className="h-3.5 w-3.5" />
        </button>
      </div>

      <div className="min-h-0 flex-1 space-y-4 overflow-y-auto p-3.5">
        {/* 标题 */}
        <div>
          <label className="mb-1.5 block text-[11px] font-medium" style={{ color: 'var(--wf-text-dim)' }}>
            页面标题
          </label>
          <input
            value={title}
            onChange={(e) => setTitle(e.target.value)}
            placeholder="显示在文件树与标签页的名称"
            className="w-full rounded-lg border px-2.5 py-1.5 text-[12.5px] outline-none focus:border-[var(--wf-accent)]"
            style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
          />
        </div>

        {/* 置顶开关 */}
        <div
          className="flex items-center justify-between rounded-lg border px-3 py-2"
          style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)' }}
        >
          <div className="flex items-center gap-2">
            <Pin className="h-3.5 w-3.5 rotate-45" style={{ color: pinned ? 'var(--wf-warning)' : 'var(--wf-text-muted)' }} />
            <span className="text-[12px] font-medium">置顶显示</span>
          </div>
          <button
            type="button"
            onClick={() => setPinned((p) => !p)}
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

        {/* 标签管理 */}
        <div>
          <label className="mb-1.5 block text-[11px] font-medium" style={{ color: 'var(--wf-text-dim)' }}>
            标签（回车添加）
          </label>
          <div
            className="rounded-lg border p-2 focus-within:border-[var(--wf-accent)]"
            style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)' }}
          >
            <div className="flex flex-wrap gap-1.5">
              {tags.map((t) => (
                <span
                  key={t}
                  className="inline-flex items-center gap-1 rounded-full px-2 py-0.5 text-[11px] font-medium"
                  style={{ backgroundColor: 'var(--wf-accent-soft)', color: 'var(--wf-accent)' }}
                >
                  <Hash className="h-2.5 w-2.5" />
                  {t}
                  <button
                    type="button"
                    onClick={() => removeTag(t)}
                    className="rounded-full p-0.5 hover:bg-black/15"
                  >
                    <X className="h-2.5 w-2.5" />
                  </button>
                </span>
              ))}
              <input
                value={tagInput}
                onChange={(e) => setTagInput(e.target.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter' || e.key === ',') {
                    e.preventDefault();
                    addTag(tagInput);
                  } else if (e.key === 'Backspace' && !tagInput && tags.length > 0) {
                    removeTag(tags[tags.length - 1]);
                  }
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
                  className="rounded-full border px-2 py-0.5 text-[10.5px] transition-colors hover:border-[var(--wf-accent)] hover:text-[var(--wf-accent)]"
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
          <label className="mb-1.5 flex items-center justify-between text-[11px] font-medium" style={{ color: 'var(--wf-text-dim)' }}>
            <span>原始网页链接</span>
            {sourceUrl && /^https?:\/\//i.test(sourceUrl) && (
              <button
                type="button"
                onClick={() => postNative({ type: 'open:external-url', url: sourceUrl })}
                className="inline-flex items-center gap-1 hover:underline"
                style={{ color: 'var(--wf-accent)' }}
              >
                打开 <ExternalLink className="h-3 w-3" />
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
              onChange={(e) => setSourceUrl(e.target.value)}
              placeholder="https://..."
              className="w-full bg-transparent text-[12px] outline-none placeholder:text-[var(--wf-text-muted)]"
              style={{ color: 'var(--wf-text)' }}
            />
          </div>
        </div>

        {/* 备注描述 */}
        <div>
          <label className="mb-1.5 block text-[11px] font-medium" style={{ color: 'var(--wf-text-dim)' }}>
            备注摘要
          </label>
          <textarea
            value={description}
            onChange={(e) => setDescription(e.target.value)}
            rows={3}
            placeholder="记录该网页的要点或收藏原因…"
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
            <span className="truncate font-mono">{tab.path}</span>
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

      {/* 底部保存按钮 */}
      <div className="border-t p-3" style={{ borderColor: 'var(--wf-border)' }}>
        <button
          type="button"
          disabled={saving}
          onClick={() => void handleSave()}
          className="flex w-full items-center justify-center gap-1.5 rounded-lg py-2 text-[12.5px] font-semibold transition-opacity hover:opacity-90 disabled:opacity-50"
          style={{ backgroundColor: 'var(--wf-accent)', color: 'var(--wf-accent-fg)' }}
        >
          <Save className="h-3.5 w-3.5" />
          {saving ? '保存中…' : '保存属性到 HTML 头部'}
        </button>
      </div>
    </aside>
  );
};
