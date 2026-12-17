import React, { useEffect, useState } from 'react';
import {
  Check,
  Code2,
  Eye,
  Keyboard,
  Minus,
  Moon,
  Palette,
  Plus,
  RefreshCw,
  SlidersHorizontal,
  Sun,
  X,
} from 'lucide-react';
import { DARK_THEMES, LIGHT_THEMES, THEMES } from '../themes';
import type { AppSettings } from '../types';

interface SettingsModalProps {
  open: boolean;
  initialTab?: 'preferences' | 'shortcuts';
  settings: AppSettings;
  version: string;
  onUpdateSettings: (patch: Partial<AppSettings>) => void;
  onCheckUpdates: () => void;
  onClose: () => void;
}

const SHORTCUT_GROUPS: { title: string; items: { keys: string; desc: string }[] }[] = [
  {
    title: '浏览与标签页',
    items: [
      { keys: 'Ctrl + K / P', desc: 'Spotlight 快速打开页面或命令' },
      { keys: 'Ctrl + F', desc: '在当前网页中查找并高亮定位' },
      { keys: 'Ctrl + Tab', desc: '切换到下一个标签页（Shift 反向）' },
      { keys: 'Ctrl + W / 中键', desc: '关闭当前标签页' },
      { keys: 'Ctrl + Shift + T', desc: '恢复最近关闭的标签页' },
      { keys: 'Ctrl + = / - / 0', desc: '放大 / 缩小 / 重置阅读缩放' },
      { keys: 'Ctrl + B', desc: '展开 / 收起左侧边栏（专注阅读）' },
      { keys: 'Ctrl + Shift + B', desc: '在系统默认浏览器中打开' },
    ],
  },
  {
    title: '收藏与整理',
    items: [
      { keys: 'Ctrl + Shift + F', desc: '侧边栏全文搜索（点击直达高亮位置）' },
      { keys: 'Ctrl + O', desc: '打开或切换本地收藏库 (Vault)' },
      { keys: 'Ctrl + N', desc: '在当前目录新建 HTML 页面' },
      { keys: 'F2 / Delete', desc: '文件树行内重命名 / 删除选中项' },
      { keys: 'F5', desc: '刷新收藏库文件树' },
      { keys: '拖拽 .html 到窗口', desc: '任意位置直接导入离线网页' },
    ],
  },
  {
    title: '编辑、Git 与工具',
    items: [
      { keys: 'Ctrl + 3 / 2 / 1', desc: '切换 沉浸预览 / 分屏 / 纯源码' },
      { keys: 'Ctrl + S', desc: '保存当前 HTML 修改' },
      { keys: 'Ctrl + `', desc: '展开 / 收起内置 ConPTY 终端' },
      { keys: 'Ctrl + Shift + C / H', desc: 'Git 变更提交 / 提交历史 Diff' },
      { keys: 'Ctrl + Shift + L / P', desc: 'Git Pull 拉取 / Push 推送' },
      { keys: 'Ctrl + ,', desc: '打开设置与快捷键面板' },
    ],
  },
];

export const SettingsModal: React.FC<SettingsModalProps> = ({
  open,
  initialTab = 'preferences',
  settings,
  version,
  onUpdateSettings,
  onCheckUpdates,
  onClose,
}) => {
  const [tab, setTab] = useState<'preferences' | 'shortcuts'>(initialTab);

  useEffect(() => {
    if (open) setTab(initialTab);
  }, [open, initialTab]);

  useEffect(() => {
    if (!open) return;
    const onEsc = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        e.preventDefault();
        onClose();
      }
    };
    window.addEventListener('keydown', onEsc);
    return () => window.removeEventListener('keydown', onEsc);
  }, [open, onClose]);

  if (!open) return null;

  const zoom = settings.previewZoom ?? 100;
  const sort = settings.sidebarSort ?? 'name';

  return (
    <div
      className="fixed inset-0 z-50 flex items-center justify-center bg-black/55 p-4 backdrop-blur-xs"
      onMouseDown={(e) => {
        if (e.target === e.currentTarget) onClose();
      }}
    >
      <div
        role="dialog"
        aria-modal="true"
        aria-label="偏好设置与快捷键"
        className="wf-animate-pop wf-popover-shadow flex max-h-[84vh] w-[660px] max-w-[94vw] flex-col overflow-hidden rounded-2xl border"
        style={{ backgroundColor: 'var(--wf-surface)', borderColor: 'var(--wf-border-strong)' }}
      >
        {/* 头部 */}
        <div
          className="flex h-[48px] shrink-0 items-center justify-between border-b px-4"
          style={{ backgroundColor: 'var(--wf-sidebar)', borderColor: 'var(--wf-border)' }}
        >
          <div className="flex items-center gap-3">
            <span className="text-[14px] font-semibold">设置与快捷键</span>
            <div className="flex items-center rounded-lg p-0.5 text-[12px]" style={{ backgroundColor: 'var(--wf-bg)' }}>
              {[
                { id: 'preferences', label: '偏好设置', icon: SlidersHorizontal },
                { id: 'shortcuts', label: '快捷键速查', icon: Keyboard },
              ].map(({ id, label, icon: Icon }) => {
                const active = tab === id;
                return (
                  <button
                    key={id}
                    type="button"
                    onClick={() => setTab(id as 'preferences' | 'shortcuts')}
                    className="flex items-center gap-1.5 rounded-md px-3 py-1 font-medium transition-colors"
                    style={{
                      backgroundColor: active ? 'var(--wf-surface)' : 'transparent',
                      color: active ? 'var(--wf-text)' : 'var(--wf-text-muted)',
                    }}
                  >
                    <Icon className="h-3.5 w-3.5" />
                    {label}
                  </button>
                );
              })}
            </div>
          </div>
          <button
            type="button"
            onClick={onClose}
            aria-label="关闭设置"
            className="flex h-7 w-7 items-center justify-center rounded-lg hover:bg-[var(--wf-hover)]"
            style={{ color: 'var(--wf-text-dim)' }}
          >
            <X className="h-4 w-4" />
          </button>
        </div>

        {/* 内容区 */}
        <div className="min-h-0 flex-1 overflow-y-auto p-5">
          {tab === 'preferences' ? (
            <div className="space-y-6">
              {/* 1. 界面主题 */}
              <section>
                <div className="mb-2.5 flex items-center gap-1.5 text-[12px] font-semibold" style={{ color: 'var(--wf-text-dim)' }}>
                  <Palette className="h-3.5 w-3.5" style={{ color: 'var(--wf-accent)' }} />
                  界面主题（{THEMES.length} 套精选配色）
                </div>
                <div className="space-y-3">
                  {[
                    { label: `浅色阅读 (${LIGHT_THEMES.length})`, icon: Sun, list: LIGHT_THEMES },
                    { label: `深色沉浸 (${DARK_THEMES.length})`, icon: Moon, list: DARK_THEMES },
                  ].map(({ label, icon: GroupIcon, list }) => (
                    <div key={label}>
                      <div className="mb-1.5 flex items-center gap-1.5 text-[11px] font-medium" style={{ color: 'var(--wf-text-muted)' }}>
                        <GroupIcon className="h-3 w-3" />
                        <span>{label}</span>
                      </div>
                      <div className="grid grid-cols-2 gap-2 sm:grid-cols-4">
                        {list.map((t) => {
                          const selected = t.id === settings.themeId;
                          return (
                            <button
                              key={t.id}
                              type="button"
                              onClick={() => onUpdateSettings({ themeId: t.id })}
                              className="flex flex-col gap-1.5 rounded-xl border p-2 text-left transition-colors hover:border-[var(--wf-accent)]"
                              style={{
                                backgroundColor: selected ? 'var(--wf-accent-soft)' : 'var(--wf-bg)',
                                borderColor: selected ? 'var(--wf-accent)' : 'var(--wf-border)',
                              }}
                            >
                              <div className="flex items-center justify-between gap-2">
                                {/* 迷你界面色块预览 */}
                                <span
                                  className="flex h-6 w-11 overflow-hidden rounded-md border"
                                  style={{ backgroundColor: t.vars.bg, borderColor: t.vars.borderStrong }}
                                >
                                  <span className="h-full w-3 shrink-0" style={{ backgroundColor: t.vars.sidebar }} />
                                  <span className="flex flex-1 flex-col justify-between p-1">
                                    <span className="h-1 w-4 rounded-full" style={{ backgroundColor: t.vars.accent }} />
                                    <span className="h-0.5 w-full rounded-full opacity-55" style={{ backgroundColor: t.vars.textMuted }} />
                                  </span>
                                </span>
                                {selected && <Check className="h-3.5 w-3.5 shrink-0" style={{ color: 'var(--wf-accent)' }} />}
                              </div>
                              <div>
                                <div className="truncate text-[12px] font-semibold" style={{ color: selected ? 'var(--wf-accent)' : 'var(--wf-text)' }}>
                                  {t.name}
                                </div>
                                <div className="truncate text-[10.5px]" style={{ color: 'var(--wf-text-muted)' }}>
                                  {t.subtitle}
                                </div>
                              </div>
                            </button>
                          );
                        })}
                      </div>
                    </div>
                  ))}
                </div>
              </section>

              {/* 2. 浏览与整理体验 */}
              <section>
                <div className="mb-2.5 flex items-center gap-1.5 text-[12px] font-semibold" style={{ color: 'var(--wf-text-dim)' }}>
                  <Eye className="h-3.5 w-3.5" style={{ color: 'var(--wf-accent)' }} />
                  浏览与收藏整理
                </div>
                <div className="divide-y rounded-xl border" style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)' }}>
                  <div className="flex items-center justify-between gap-4 px-3.5 py-2.5" style={{ borderColor: 'var(--wf-border)' }}>
                    <div>
                      <div className="text-[12.5px] font-medium">默认页面视图</div>
                      <div className="text-[11px]" style={{ color: 'var(--wf-text-muted)' }}>打开收藏网页时的默认模式</div>
                    </div>
                    <div className="flex items-center rounded-lg p-0.5 text-[12px]" style={{ backgroundColor: 'var(--wf-surface)' }}>
                      {(
                        [
                          { id: 'preview', label: '沉浸预览' },
                          { id: 'split', label: '分屏' },
                          { id: 'source', label: '源码' },
                        ] as const
                      ).map((m) => (
                        <button
                          key={m.id}
                          type="button"
                          onClick={() => onUpdateSettings({ viewMode: m.id })}
                          className="rounded-md px-2.5 py-1 font-medium transition-colors"
                          style={{
                            backgroundColor: settings.viewMode === m.id ? 'var(--wf-accent-soft)' : 'transparent',
                            color: settings.viewMode === m.id ? 'var(--wf-accent)' : 'var(--wf-text-dim)',
                          }}
                        >
                          {m.label}
                        </button>
                      ))}
                    </div>
                  </div>

                  <div className="flex items-center justify-between gap-4 px-3.5 py-2.5" style={{ borderColor: 'var(--wf-border)' }}>
                    <div>
                      <div className="text-[12.5px] font-medium">阅读默认缩放</div>
                      <div className="text-[11px]" style={{ color: 'var(--wf-text-muted)' }}>也可用 Ctrl + = / - / 0 随时调节</div>
                    </div>
                    <div className="flex items-center gap-1.5">
                      <button
                        type="button"
                        onClick={() => onUpdateSettings({ previewZoom: Math.max(50, zoom - 10) })}
                        className="flex h-7 w-7 items-center justify-center rounded-md border hover:bg-[var(--wf-hover)]"
                        style={{ borderColor: 'var(--wf-border)' }}
                      >
                        <Minus className="h-3.5 w-3.5" />
                      </button>
                      <button
                        type="button"
                        onClick={() => onUpdateSettings({ previewZoom: 100 })}
                        title="重置为 100%"
                        className="w-12 rounded-md py-1 text-center font-mono text-[12px] hover:bg-[var(--wf-hover)]"
                      >
                        {zoom}%
                      </button>
                      <button
                        type="button"
                        onClick={() => onUpdateSettings({ previewZoom: Math.min(200, zoom + 10) })}
                        className="flex h-7 w-7 items-center justify-center rounded-md border hover:bg-[var(--wf-hover)]"
                        style={{ borderColor: 'var(--wf-border)' }}
                      >
                        <Plus className="h-3.5 w-3.5" />
                      </button>
                    </div>
                  </div>

                  <div className="flex items-center justify-between gap-4 px-3.5 py-2.5" style={{ borderColor: 'var(--wf-border)' }}>
                    <div>
                      <div className="text-[12.5px] font-medium">侧栏页面排序方式</div>
                      <div className="text-[11px]" style={{ color: 'var(--wf-text-muted)' }}>置顶页面始终优先显示在顶部</div>
                    </div>
                    <div className="flex items-center rounded-lg p-0.5 text-[12px]" style={{ backgroundColor: 'var(--wf-surface)' }}>
                      {(
                        [
                          { id: 'name', label: '按名称' },
                          { id: 'modified', label: '按最近修改' },
                        ] as const
                      ).map((opt) => (
                        <button
                          key={opt.id}
                          type="button"
                          onClick={() => onUpdateSettings({ sidebarSort: opt.id })}
                          className="rounded-md px-2.5 py-1 font-medium transition-colors"
                          style={{
                            backgroundColor: sort === opt.id ? 'var(--wf-accent-soft)' : 'transparent',
                            color: sort === opt.id ? 'var(--wf-accent)' : 'var(--wf-text-dim)',
                          }}
                        >
                          {opt.label}
                        </button>
                      ))}
                    </div>
                  </div>
                </div>
              </section>

              {/* 3. 源码编辑器（低频可选） */}
              <section>
                <div className="mb-2.5 flex items-center gap-1.5 text-[12px] font-semibold" style={{ color: 'var(--wf-text-dim)' }}>
                  <Code2 className="h-3.5 w-3.5" style={{ color: 'var(--wf-accent)' }} />
                  HTML 源码编辑器
                </div>
                <div className="divide-y rounded-xl border" style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)' }}>
                  <div className="flex items-center justify-between px-3.5 py-2.5" style={{ borderColor: 'var(--wf-border)' }}>
                    <span className="text-[12.5px] font-medium">字体大小</span>
                    <div className="flex items-center gap-1.5">
                      <button
                        type="button"
                        onClick={() => onUpdateSettings({ editorFontSize: Math.max(11, settings.editorFontSize - 1) })}
                        className="flex h-7 w-7 items-center justify-center rounded-md border hover:bg-[var(--wf-hover)]"
                        style={{ borderColor: 'var(--wf-border)' }}
                      >
                        <Minus className="h-3.5 w-3.5" />
                      </button>
                      <span className="w-10 text-center font-mono text-[12px]">{settings.editorFontSize}px</span>
                      <button
                        type="button"
                        onClick={() => onUpdateSettings({ editorFontSize: Math.min(24, settings.editorFontSize + 1) })}
                        className="flex h-7 w-7 items-center justify-center rounded-md border hover:bg-[var(--wf-hover)]"
                        style={{ borderColor: 'var(--wf-border)' }}
                      >
                        <Plus className="h-3.5 w-3.5" />
                      </button>
                    </div>
                  </div>

                  <label className="flex cursor-pointer items-center justify-between px-3.5 py-2.5 text-[12.5px]" style={{ borderColor: 'var(--wf-border)' }}>
                    <span className="font-medium">自动换行 (Word Wrap)</span>
                    <input
                      type="checkbox"
                      checked={settings.editorWordWrap}
                      onChange={(e) => onUpdateSettings({ editorWordWrap: e.target.checked })}
                      className="h-4 w-4 accent-[var(--wf-accent)]"
                    />
                  </label>

                  <label className="flex cursor-pointer items-center justify-between px-3.5 py-2.5 text-[12.5px]" style={{ borderColor: 'var(--wf-border)' }}>
                    <span className="font-medium">右侧代码缩略图 (Minimap)</span>
                    <input
                      type="checkbox"
                      checked={settings.editorMinimap}
                      onChange={(e) => onUpdateSettings({ editorMinimap: e.target.checked })}
                      className="h-4 w-4 accent-[var(--wf-accent)]"
                    />
                  </label>
                </div>
              </section>

              {/* 4. 软件版本与更新 */}
              <section
                className="flex items-center justify-between rounded-xl border px-3.5 py-3"
                style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)' }}
              >
                <div>
                  <div className="text-[12.5px] font-semibold">WebForge v{version}</div>
                  <div className="text-[11px]" style={{ color: 'var(--wf-text-muted)' }}>离线 HTML 网页收藏与整理工作台</div>
                </div>
                <button
                  type="button"
                  onClick={() => {
                    onClose();
                    onCheckUpdates();
                  }}
                  className="inline-flex h-8 items-center gap-1.5 rounded-lg border px-3 text-[12px] font-medium transition-colors hover:bg-[var(--wf-hover)]"
                  style={{ borderColor: 'var(--wf-border-strong)', color: 'var(--wf-text)' }}
                >
                  <RefreshCw className="h-3.5 w-3.5" style={{ color: 'var(--wf-accent)' }} />
                  检查更新
                </button>
              </section>
            </div>
          ) : (
            <div className="space-y-5">
              {SHORTCUT_GROUPS.map((group) => (
                <section key={group.title}>
                  <h3 className="mb-2 text-[12px] font-semibold" style={{ color: 'var(--wf-text-dim)' }}>
                    {group.title}
                  </h3>
                  <div className="divide-y rounded-xl border" style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)' }}>
                    {group.items.map((item) => (
                      <div key={item.keys} className="flex items-center justify-between gap-4 px-3.5 py-2" style={{ borderColor: 'var(--wf-border)' }}>
                        <span className="text-[12.5px]" style={{ color: 'var(--wf-text)' }}>{item.desc}</span>
                        <kbd
                          className="shrink-0 rounded-md border px-2 py-0.5 font-mono text-[11px]"
                          style={{
                            backgroundColor: 'var(--wf-surface)',
                            borderColor: 'var(--wf-border)',
                            color: 'var(--wf-text-dim)',
                          }}
                        >
                          {item.keys}
                        </kbd>
                      </div>
                    ))}
                  </div>
                </section>
              ))}
            </div>
          )}
        </div>
      </div>
    </div>
  );
};
