import React from 'react';
import {
  Clock,
  Command,
  FileCode2,
  FilePlus2,
  FolderOpen,
  Globe,
  Sparkles,
  Upload,
} from 'lucide-react';
import type { VaultSnapshot } from '../types';

interface WelcomeViewProps {
  vault: VaultSnapshot;
  recentVaults: string[];
  onPickVault: () => void;
  onOpenVault: (path: string) => void;
  onNewFile: () => void;
  onScrapeUrl: () => void;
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
  onOpenCommandPalette,
  onOpenFile,
}) => {
  const recentFileInfos = vault.recentFiles
    .map((p) => vault.files.find((f) => f.relativePath === p))
    .filter((f): f is NonNullable<typeof f> => Boolean(f))
    .slice(0, 6);

  return (
    <div className="flex h-full w-full items-center justify-center overflow-y-auto p-8 select-none">
      <div className="w-full max-w-[640px]">
        {/* Hero */}
        <div className="mb-8 flex items-center gap-4">
          <div className="flex h-14 w-14 shrink-0 items-center justify-center rounded-2xl shadow-lg" style={{ background: 'linear-gradient(135deg, #5b6ee1 0%, #242b52 100%)' }}>
            <svg width="30" height="30" viewBox="0 0 24 24" fill="none">
              <path d="M8.5 8.5L5.2 12L8.5 15.5" stroke="#f5b971" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" />
              <path d="M15.5 8.5L18.8 12L15.5 15.5" stroke="#f5b971" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" />
              <path d="M13.2 7.5L10.8 16.5" stroke="#eef2ff" strokeWidth="1.8" strokeLinecap="round" />
            </svg>
          </div>
          <div>
            <h1 className="text-[22px] font-bold tracking-tight" style={{ color: 'var(--wf-text)' }}>
              {vault.isOpen ? vault.vaultName : '欢迎使用 WebForge'}
            </h1>
            <p className="mt-0.5 text-[13px]" style={{ color: 'var(--wf-text-dim)' }}>
              {vault.isOpen
                ? `已索引 ${vault.fileCount} 个 HTML 页面 · ${vault.tags.length} 个标签 · 本地优先知识库`
                : '把网页锻造成你的离线 HTML 知识库 · 仿 Obsidian · Git 同步 · 真实 ConPTY 终端'}
            </p>
          </div>
        </div>

        {/* 快捷动作卡片 */}
        <div className="grid grid-cols-2 gap-3 sm:grid-cols-4">
          {vault.isOpen ? (
            <>
              <ActionCard
                icon={FilePlus2}
                title="新建页面"
                subtitle="Ctrl+N"
                accent
                onClick={onNewFile}
              />
              <ActionCard
                icon={Globe}
                title="抓取网页"
                subtitle="内联 CSS/图片"
                onClick={onScrapeUrl}
              />
              <ActionCard
                icon={Command}
                title="命令面板"
                subtitle="Ctrl+K"
                onClick={onOpenCommandPalette}
              />
              <ActionCard
                icon={FolderOpen}
                title="切换 Vault"
                subtitle="Ctrl+O"
                onClick={onPickVault}
              />
            </>
          ) : (
            <>
              <ActionCard
                icon={FolderOpen}
                title="打开 Vault"
                subtitle="Ctrl+O"
                accent
                onClick={onPickVault}
              />
              <ActionCard
                icon={Command}
                title="命令面板"
                subtitle="Ctrl+K"
                onClick={onOpenCommandPalette}
              />
              <ActionCard
                icon={Sparkles}
                title="多主题切换"
                subtitle="8 套暗色/莫兰迪"
                onClick={onOpenCommandPalette}
              />
              <ActionCard
                icon={Upload}
                title="拖入导入"
                subtitle="拖放 .html 文件"
                onClick={onPickVault}
              />
            </>
          )}
        </div>

        {/* 最近页面 或 最近 Vault */}
        {vault.isOpen && recentFileInfos.length > 0 && (
          <div className="mt-7">
            <div className="mb-2.5 flex items-center gap-1.5 text-[11.5px] font-semibold tracking-wider uppercase" style={{ color: 'var(--wf-text-muted)' }}>
              <Clock className="h-3.5 w-3.5" />
              最近打开
            </div>
            <div className="grid grid-cols-1 gap-1.5 sm:grid-cols-2">
              {recentFileInfos.map((f) => (
                <button
                  key={f.relativePath}
                  type="button"
                  onClick={() => onOpenFile(f.relativePath)}
                  className="flex items-center gap-2.5 rounded-xl border px-3 py-2.5 text-left transition-all hover:border-[var(--wf-accent)] hover:bg-[var(--wf-hover)]"
                  style={{ backgroundColor: 'var(--wf-sidebar)', borderColor: 'var(--wf-border)' }}
                >
                  <FileCode2 className="h-4 w-4 shrink-0" style={{ color: 'var(--wf-accent)' }} />
                  <div className="min-w-0 flex-1">
                    <div className="truncate text-[12.5px] font-medium">{f.title || f.fileName}</div>
                    <div className="truncate text-[10.5px]" style={{ color: 'var(--wf-text-muted)' }}>
                      {f.relativePath}
                    </div>
                  </div>
                </button>
              ))}
            </div>
          </div>
        )}

        {!vault.isOpen && recentVaults.length > 0 && (
          <div className="mt-7">
            <div className="mb-2.5 flex items-center gap-1.5 text-[11.5px] font-semibold tracking-wider uppercase" style={{ color: 'var(--wf-text-muted)' }}>
              <Clock className="h-3.5 w-3.5" />
              最近使用的 Vault
            </div>
            <div className="space-y-1.5">
              {recentVaults.slice(0, 5).map((vp) => {
                const name = vp.split(/[\\/]/).filter(Boolean).pop() || vp;
                return (
                  <button
                    key={vp}
                    type="button"
                    onClick={() => onOpenVault(vp)}
                    className="flex w-full items-center gap-3 rounded-xl border px-3.5 py-2.5 text-left transition-all hover:border-[var(--wf-accent)] hover:bg-[var(--wf-hover)]"
                    style={{ backgroundColor: 'var(--wf-sidebar)', borderColor: 'var(--wf-border)' }}
                  >
                    <FolderOpen className="h-4 w-4 shrink-0" style={{ color: 'var(--wf-accent)' }} />
                    <div className="min-w-0 flex-1">
                      <div className="truncate text-[13px] font-medium">{name}</div>
                      <div className="truncate text-[11px]" style={{ color: 'var(--wf-text-muted)' }}>{vp}</div>
                    </div>
                  </button>
                );
              })}
            </div>
          </div>
        )}

        {/* 快捷键提示底栏 */}
        <div
          className="mt-8 flex flex-wrap items-center justify-between gap-2 rounded-xl border px-4 py-2.5 text-[11.5px]"
          style={{ backgroundColor: 'var(--wf-sidebar)', borderColor: 'var(--wf-border)', color: 'var(--wf-text-muted)' }}
        >
          <span><kbd className="rounded px-1.5 py-0.5 font-mono" style={{ backgroundColor: 'var(--wf-surface)', color: 'var(--wf-text-dim)' }}>Ctrl+1/2/3</kbd> 切换源码/分屏/预览</span>
          <span><kbd className="rounded px-1.5 py-0.5 font-mono" style={{ backgroundColor: 'var(--wf-surface)', color: 'var(--wf-text-dim)' }}>Ctrl+`</kbd> 集成终端</span>
          <span><kbd className="rounded px-1.5 py-0.5 font-mono" style={{ backgroundColor: 'var(--wf-surface)', color: 'var(--wf-text-dim)' }}>Ctrl+Shift+F</kbd> 全文搜索</span>
          <span><kbd className="rounded px-1.5 py-0.5 font-mono" style={{ backgroundColor: 'var(--wf-surface)', color: 'var(--wf-text-dim)' }}>F2</kbd> 行内重命名</span>
        </div>
      </div>
    </div>
  );
};

const ActionCard: React.FC<{
  icon: React.FC<{ className?: string; style?: React.CSSProperties }>;
  title: string;
  subtitle: string;
  accent?: boolean;
  onClick: () => void;
}> = ({ icon: Icon, title, subtitle, accent, onClick }) => (
  <button
    type="button"
    onClick={onClick}
    className="group flex flex-col items-start rounded-xl border p-3.5 text-left transition-all hover:-translate-y-0.5 hover:border-[var(--wf-accent)]"
    style={{
      backgroundColor: accent ? 'var(--wf-accent-soft)' : 'var(--wf-sidebar)',
      borderColor: accent ? 'color-mix(in srgb, var(--wf-accent) 40%, transparent)' : 'var(--wf-border)',
    }}
  >
    <Icon className="mb-2.5 h-5 w-5" style={{ color: 'var(--wf-accent)' }} />
    <div className="text-[13px] font-semibold" style={{ color: 'var(--wf-text)' }}>{title}</div>
    <div className="mt-0.5 text-[11px]" style={{ color: 'var(--wf-text-muted)' }}>{subtitle}</div>
  </button>
);
