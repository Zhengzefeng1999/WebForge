import React from 'react';
import {
  Bookmark,
  Clock,
  FilePlus2,
  FolderOpen,
  Globe,
  Hash,
  Pin,
  Search,
  Upload,
} from 'lucide-react';
import type { VaultFileInfo, VaultSnapshot } from '../types';

interface WelcomeViewProps {
  vault: VaultSnapshot;
  recentVaults: string[];
  onPickVault: () => void;
  onOpenVault: (path: string) => void;
  onNewFile: () => void;
  onScrapeUrl: () => void;
  onImport: (targetFolder?: string) => void;
  onOpenCommandPalette: () => void;
  onOpenFile: (path: string) => void;
  onSelectTag?: (tag: string) => void;
}

function formatRelativeTime(iso?: string): string {
  if (!iso) return '';
  const ts = new Date(iso).getTime();
  if (Number.isNaN(ts)) return '';
  const diffSec = Math.max(0, Math.floor((Date.now() - ts) / 1000));
  if (diffSec < 60) return '刚刚';
  const diffMin = Math.floor(diffSec / 60);
  if (diffMin < 60) return `${diffMin} 分钟前`;
  const diffHr = Math.floor(diffMin / 60);
  if (diffHr < 24) return `${diffHr} 小时前`;
  const diffDay = Math.floor(diffHr / 24);
  if (diffDay === 1) return '昨天';
  if (diffDay < 7) return `${diffDay} 天前`;
  const d = new Date(ts);
  return `${d.getMonth() + 1}/${d.getDate()}`;
}

function extractDomain(url?: string | null): string {
  if (!url) return '';
  try {
    return new URL(url).hostname.replace(/^www\./, '');
  } catch {
    return '';
  }
}

export const WelcomeView: React.FC<WelcomeViewProps> = ({
  vault,
  recentVaults,
  onPickVault,
  onOpenVault,
  onNewFile,
  onScrapeUrl,
  onImport,
  onOpenCommandPalette,
  onOpenFile,
  onSelectTag,
}) => {
  const pinnedPages = vault.files.filter((file) => file.pinned).slice(0, 6);
  const recentPages = vault.recentFiles
    .map((path) => vault.files.find((file) => file.relativePath === path))
    .filter((file): file is VaultFileInfo => Boolean(file && !file.pinned))
    .slice(0, 6);

  // 若暂无最近浏览记录，展示最近更新的收藏网页，方便直接开读
  const latestPages =
    recentPages.length === 0
      ? [...vault.files]
          .filter((f) => !f.pinned)
          .sort((a, b) => (b.lastModified || '').localeCompare(a.lastModified || ''))
          .slice(0, 6)
      : [];

  const secondaryList = recentPages.length > 0
    ? { title: '最近浏览', pages: recentPages }
    : { title: '最近收藏', pages: latestPages };

  return (
    <div className="flex h-full w-full flex-col items-center overflow-y-auto px-6 py-8">
      <div className="my-auto w-full max-w-[780px] space-y-6">
        {/* 头部概览 */}
        <div className="flex flex-wrap items-center justify-between gap-4">
          <div className="flex min-w-0 items-center gap-3.5">
            <div
              className="flex h-12 w-12 shrink-0 items-center justify-center rounded-2xl border"
              style={{
                backgroundColor: 'var(--wf-accent-soft)',
                borderColor: 'color-mix(in srgb, var(--wf-accent) 28%, transparent)',
                color: 'var(--wf-accent)',
              }}
            >
              {vault.isOpen ? <Bookmark className="h-5 w-5" /> : <FolderOpen className="h-5 w-5" />}
            </div>
            <div className="min-w-0">
              <h1 className="truncate text-[22px] font-semibold tracking-tight">
                {vault.isOpen ? vault.vaultName : '打开你的离线网页收藏库'}
              </h1>
              <p className="mt-0.5 text-[12.5px]" style={{ color: 'var(--wf-text-dim)' }}>
                {vault.isOpen
                  ? `${vault.fileCount} 篇收藏网页 · ${vault.tags.length} 个标签 · ${vault.folders.length} 个分类目录`
                  : '选择一个本地文件夹，离线收藏、分类整理并随时阅读网页。'}
              </p>
            </div>
          </div>

          {/* 主动作组（收藏/整理优先） */}
          <div className="flex flex-wrap items-center gap-2">
            {vault.isOpen ? (
              <>
                <button
                  type="button"
                  onClick={onScrapeUrl}
                  className="inline-flex h-9 items-center gap-1.5 rounded-lg px-3.5 text-[12.5px] font-semibold transition-opacity hover:opacity-90"
                  style={{ backgroundColor: 'var(--wf-accent)', color: 'var(--wf-accent-fg)' }}
                >
                  <Globe className="h-4 w-4" />
                  抓取网页
                </button>
                <button
                  type="button"
                  onClick={() => onImport()}
                  className="inline-flex h-9 items-center gap-1.5 rounded-lg border px-3 text-[12.5px] font-medium transition-colors hover:bg-[var(--wf-hover)]"
                  style={{ backgroundColor: 'var(--wf-surface)', borderColor: 'var(--wf-border-strong)', color: 'var(--wf-text)' }}
                >
                  <Upload className="h-4 w-4" />
                  导入 HTML
                </button>
                <button
                  type="button"
                  onClick={onOpenCommandPalette}
                  title="快速打开页面或命令 (Ctrl+K)"
                  className="inline-flex h-9 items-center gap-1.5 rounded-lg border px-3 text-[12.5px] font-medium transition-colors hover:bg-[var(--wf-hover)]"
                  style={{ backgroundColor: 'var(--wf-sidebar)', borderColor: 'var(--wf-border)', color: 'var(--wf-text-dim)' }}
                >
                  <Search className="h-4 w-4" />
                  快速查找
                  <kbd className="ml-0.5 rounded px-1 py-0.5 font-mono text-[10px]" style={{ backgroundColor: 'var(--wf-surface)', color: 'var(--wf-text-muted)' }}>
                    Ctrl K
                  </kbd>
                </button>
                <button
                  type="button"
                  onClick={onNewFile}
                  title="新建空白 HTML 页面 (Ctrl+N)"
                  className="inline-flex h-9 items-center gap-1.5 rounded-lg px-2.5 text-[12px] transition-colors hover:bg-[var(--wf-hover)]"
                  style={{ color: 'var(--wf-text-muted)' }}
                >
                  <FilePlus2 className="h-3.5 w-3.5" />
                  新建
                </button>
              </>
            ) : (
              <button
                type="button"
                onClick={onPickVault}
                className="inline-flex h-9 items-center gap-2 rounded-lg px-4 text-[13px] font-semibold transition-opacity hover:opacity-90"
                style={{ backgroundColor: 'var(--wf-accent)', color: 'var(--wf-accent-fg)' }}
              >
                <FolderOpen className="h-4 w-4" />
                打开本地文件夹
              </button>
            )}
          </div>
        </div>

        {/* 快捷标签筛选条 */}
        {vault.isOpen && vault.tags.length > 0 && onSelectTag && (
          <div className="flex flex-wrap items-center gap-1.5">
            <span className="mr-1 text-[11px] font-medium" style={{ color: 'var(--wf-text-muted)' }}>
              常用标签：
            </span>
            {vault.tags.slice(0, 10).map((tag) => (
              <button
                key={tag.name}
                type="button"
                onClick={() => onSelectTag(tag.name)}
                className="inline-flex items-center gap-1.5 rounded-full border px-2.5 py-1 text-[11.5px] transition-colors hover:border-[var(--wf-accent)] hover:text-[var(--wf-accent)]"
                style={{
                  backgroundColor: 'var(--wf-sidebar)',
                  borderColor: 'var(--wf-border)',
                  color: 'var(--wf-text-dim)',
                }}
              >
                <span className="h-1.5 w-1.5 rounded-full" style={{ backgroundColor: tag.color }} />
                <span>#{tag.name}</span>
                <span className="font-mono text-[10.5px]" style={{ color: 'var(--wf-text-muted)' }}>
                  {tag.fileCount}
                </span>
              </button>
            ))}
          </div>
        )}

        {/* 置顶与最近收藏网格 */}
        {vault.isOpen && (pinnedPages.length > 0 || secondaryList.pages.length > 0) && (
          <div
            className="grid gap-5"
            style={{ gridTemplateColumns: 'repeat(auto-fit, minmax(min(100%, 300px), 1fr))' }}
          >
            {pinnedPages.length > 0 && (
              <PageList title="置顶收藏" icon={Pin} pages={pinnedPages} onOpenFile={onOpenFile} />
            )}
            {secondaryList.pages.length > 0 && (
              <PageList title={secondaryList.title} icon={Clock} pages={secondaryList.pages} onOpenFile={onOpenFile} />
            )}
          </div>
        )}

        {/* 拖拽导入轻引导 */}
        {vault.isOpen && (
          <div
            className="flex items-center justify-between gap-3 rounded-xl border border-dashed px-4 py-2.5 text-[11.5px]"
            style={{ borderColor: 'var(--wf-border)', color: 'var(--wf-text-muted)' }}
          >
            <span>提示：直接将本地 .html 文件拖入窗口任意位置即可快速归档，阅读时按 Ctrl+F 可页内查找高亮。</span>
          </div>
        )}

        {/* 未打开 Vault 时的最近文件夹 */}
        {!vault.isOpen && recentVaults.length > 0 && (
          <section>
            <h2 className="mb-2.5 flex items-center gap-2 text-[12.5px] font-semibold" style={{ color: 'var(--wf-text-dim)' }}>
              <Clock className="h-4 w-4" />
              最近使用的收藏库
            </h2>
            <div className="space-y-1.5">
              {recentVaults.slice(0, 6).map((path) => {
                const name = path.split(/[\\/]/).filter(Boolean).pop() || path;
                return (
                  <button key={path} type="button" onClick={() => onOpenVault(path)} className={rowClass} style={rowStyle}>
                    <FolderOpen className="h-4 w-4 shrink-0" style={{ color: 'var(--wf-accent)' }} />
                    <span className="min-w-0 flex-1">
                      <span className="block truncate text-[13px] font-semibold">{name}</span>
                      <span className="block truncate font-mono text-[11px]" style={{ color: 'var(--wf-text-muted)' }}>{path}</span>
                    </span>
                  </button>
                );
              })}
            </div>
          </section>
        )}
      </div>
    </div>
  );
};

const rowClass =
  'group flex w-full items-start gap-2.5 rounded-xl border px-3 py-2.5 text-left transition-colors hover:border-[var(--wf-accent)] hover:bg-[var(--wf-hover)]';
const rowStyle = { backgroundColor: 'var(--wf-sidebar)', borderColor: 'var(--wf-border)' };

function PageList({
  title,
  icon: Icon,
  pages,
  onOpenFile,
}: {
  title: string;
  icon: typeof Pin | typeof Clock;
  pages: VaultFileInfo[];
  onOpenFile: (path: string) => void;
}) {
  return (
    <section className="min-w-0">
      <h2 className="mb-2.5 flex items-center gap-1.5 text-[12px] font-semibold tracking-wide" style={{ color: 'var(--wf-text-dim)' }}>
        <Icon className="h-3.5 w-3.5" style={{ color: 'var(--wf-accent)' }} />
        {title}
      </h2>
      <div className="space-y-2">
        {pages.map((file) => {
          const domain = extractDomain(file.sourceUrl);
          const relTime = formatRelativeTime(file.lastModified);
          const folder = file.relativePath.includes('/')
            ? file.relativePath.slice(0, file.relativePath.lastIndexOf('/'))
            : '';

          return (
            <button
              key={file.relativePath}
              type="button"
              onClick={() => onOpenFile(file.relativePath)}
              className={rowClass}
              style={rowStyle}
            >
              <div className="min-w-0 flex-1">
                <div className="flex items-center justify-between gap-2">
                  <span className="truncate text-[13px] font-medium" style={{ color: 'var(--wf-text)' }}>
                    {file.title || file.fileName}
                  </span>
                  {relTime && (
                    <span className="shrink-0 text-[11px]" style={{ color: 'var(--wf-text-muted)' }}>
                      {relTime}
                    </span>
                  )}
                </div>

                <div className="mt-1 flex flex-wrap items-center gap-1.5 text-[11px]" style={{ color: 'var(--wf-text-muted)' }}>
                  {domain && (
                    <span className="inline-flex items-center gap-1 truncate max-w-[140px]">
                      <Globe className="h-2.5 w-2.5 shrink-0" />
                      <span className="truncate">{domain}</span>
                    </span>
                  )}
                  {folder && (
                    <span className="truncate max-w-[120px] font-mono opacity-80">
                      {domain ? `· ${folder}` : folder}
                    </span>
                  )}
                  {file.tags.slice(0, 3).map((tag) => (
                    <span
                      key={tag}
                      className="inline-flex items-center gap-0.5 rounded-full px-1.5 py-0.2 text-[10.5px]"
                      style={{ backgroundColor: 'var(--wf-accent-soft)', color: 'var(--wf-accent)' }}
                    >
                      <Hash className="h-2.5 w-2.5" />
                      {tag}
                    </span>
                  ))}
                </div>
              </div>
            </button>
          );
        })}
      </div>
    </section>
  );
}
