import React from 'react';
import { Clock, FileCode2, FilePlus2, FolderOpen, Globe, Pin, Search, Upload } from 'lucide-react';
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
}) => {
  const pinnedPages = vault.files.filter((file) => file.pinned).slice(0, 6);
  const recentPages = vault.recentFiles
    .map((path) => vault.files.find((file) => file.relativePath === path))
    .filter((file): file is VaultFileInfo => Boolean(file && !file.pinned))
    .slice(0, 6);

  const actions = vault.isOpen
    ? [
        { icon: Globe, label: '抓取网页', run: onScrapeUrl },
        { icon: Upload, label: '导入 HTML', run: () => onImport() },
        { icon: FilePlus2, label: '新建页面', run: onNewFile },
      ]
    : [{ icon: FolderOpen, label: '打开本地文件夹', run: onPickVault }];

  return (
    <div className="flex h-full w-full flex-col items-center overflow-y-auto p-6">
      <div className="my-auto w-full max-w-[680px]">
        <div className="mb-6 flex items-start gap-3">
          <div
            className="flex h-12 w-12 shrink-0 items-center justify-center rounded-xl"
            style={{ backgroundColor: 'var(--wf-accent-soft)', color: 'var(--wf-accent)' }}
          >
            <FolderOpen className="h-6 w-6" />
          </div>
          <div className="min-w-0">
            <h1 className="break-words text-[24px] font-semibold leading-tight">
              {vault.isOpen ? vault.vaultName : '打开你的网页库'}
            </h1>
            <p className="mt-1 text-[14px]" style={{ color: 'var(--wf-text-dim)' }}>
              {vault.isOpen
                ? `${vault.fileCount} 个 HTML 页面 · ${vault.tags.length} 个标签`
                : '选择一个本地文件夹，直接查看和编辑其中的 HTML 页面。'}
            </p>
          </div>
        </div>

        <div className="flex flex-wrap items-center gap-2">
          {actions.map(({ icon: Icon, label, run }, index) => (
            <button
              key={label}
              type="button"
              onClick={run}
              className="inline-flex min-h-9 items-center gap-2 rounded-lg border px-3 py-1.5 text-[13px] font-semibold hover:opacity-90"
              style={{
                backgroundColor: index === 0 ? 'var(--wf-accent)' : 'var(--wf-surface)',
                borderColor: index === 0 ? 'var(--wf-accent)' : 'var(--wf-border-strong)',
                color: index === 0 ? 'var(--wf-accent-fg)' : 'var(--wf-text)',
              }}
            >
              <Icon className="h-4 w-4" />
              {label}
            </button>
          ))}
          {vault.isOpen && (
            <button
              type="button"
              onClick={onOpenCommandPalette}
              title="快速打开页面或命令 (Ctrl+K)"
              className="inline-flex min-h-9 items-center gap-2 rounded-lg px-3 py-1.5 text-[13px] hover:bg-[var(--wf-hover)]"
              style={{ color: 'var(--wf-text-dim)' }}
            >
              <Search className="h-4 w-4" />
              快速打开
            </button>
          )}
        </div>

        {vault.isOpen && (
          <div
            className="mt-6 grid gap-5 empty:hidden"
            style={{ gridTemplateColumns: 'repeat(auto-fit, minmax(min(100%, 250px), 1fr))' }}
          >
            {pinnedPages.length > 0 && (
              <PageList title="置顶页面" icon={Pin} pages={pinnedPages} onOpenFile={onOpenFile} />
            )}
            {recentPages.length > 0 && (
              <PageList title="最近打开" icon={Clock} pages={recentPages} onOpenFile={onOpenFile} />
            )}
          </div>
        )}

        {!vault.isOpen && recentVaults.length > 0 && (
          <section className="mt-6">
            <h2 className="mb-2 flex items-center gap-2 text-[13px] font-semibold" style={{ color: 'var(--wf-text-dim)' }}>
              <Clock className="h-4 w-4" />
              最近使用的文件夹
            </h2>
            <div className="space-y-1.5">
              {recentVaults.slice(0, 5).map((path) => {
                const name = path.split(/[\\/]/).filter(Boolean).pop() || path;
                return (
                  <button key={path} type="button" onClick={() => onOpenVault(path)} className={rowClass} style={rowStyle}>
                    <FolderOpen className="h-4 w-4 shrink-0" style={{ color: 'var(--wf-accent)' }} />
                    <span className="min-w-0 flex-1">
                      <span className="block truncate text-[13px] font-semibold">{name}</span>
                      <span className="block truncate text-[12px]" style={{ color: 'var(--wf-text-muted)' }}>{path}</span>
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

const rowClass = 'flex w-full items-center gap-2.5 rounded-lg border px-3 py-2 text-left hover:border-[var(--wf-accent)]';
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
      <h2 className="mb-2 flex items-center gap-2 text-[13px] font-semibold" style={{ color: 'var(--wf-text-dim)' }}>
        <Icon className="h-4 w-4" />
        {title}
      </h2>
      <div className="space-y-1.5">
        {pages.map((file) => (
          <button
            key={file.relativePath}
            type="button"
            onClick={() => onOpenFile(file.relativePath)}
            className={rowClass}
            style={rowStyle}
          >
            <FileCode2 className="h-4 w-4 shrink-0" style={{ color: 'var(--wf-accent)' }} />
            <span className="min-w-0 flex-1">
              <span className="block truncate text-[13px] font-semibold">{file.title || file.fileName}</span>
              <span className="block truncate text-[12px]" style={{ color: 'var(--wf-text-muted)' }}>{file.relativePath}</span>
            </span>
          </button>
        ))}
      </div>
    </section>
  );
}