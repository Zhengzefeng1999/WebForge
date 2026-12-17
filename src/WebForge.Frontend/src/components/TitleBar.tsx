import React, { useEffect, useRef, useState } from 'react';
import {
  Check,
  ChevronDown,
  FolderOpen,
  GitBranch,
  History,
  Minus,
  Moon,
  Palette,
  PanelLeftClose,
  PanelLeftOpen,
  Search,
  Square,
  Copy,
  Sun,
  Terminal,
  X,
  ArrowDownToLine,
  ArrowUpFromLine,
  AlertTriangle,
  FolderRoot,
  Settings,
} from 'lucide-react';
import { DARK_THEMES, LIGHT_THEMES, type ThemeDefinition } from '../themes';
import type { GitOverview, VaultSnapshot } from '../types';
import { postNative } from '../api';

interface TitleBarProps {
  vault: VaultSnapshot;
  git: GitOverview | null;
  recentVaults: string[];
  activeTheme: ThemeDefinition;
  sidebarCollapsed: boolean;
  terminalOpen: boolean;
  isMaximized: boolean;
  isSyncing: boolean;
  onToggleSidebar: () => void;
  onPickVault: () => void;
  onOpenVault: (path: string) => void;
  onRevealVault: () => void;
  onOpenCommandPalette: () => void;
  onSelectTheme: (themeId: string) => void;
  onToggleTerminal: () => void;
  onOpenGitModal: (tab: 'changes' | 'history' | 'config') => void;
  onGitPull: () => void;
  onGitPush: () => void;
  onOpenSettings: () => void;
}

export const TitleBar: React.FC<TitleBarProps> = ({
  vault,
  git,
  recentVaults,
  activeTheme,
  sidebarCollapsed,
  terminalOpen,
  isMaximized,
  isSyncing,
  onToggleSidebar,
  onPickVault,
  onOpenVault,
  onRevealVault,
  onOpenCommandPalette,
  onSelectTheme,
  onToggleTerminal,
  onOpenGitModal,
  onGitPull,
  onGitPush,
  onOpenSettings,
}) => {
  const [vaultMenuOpen, setVaultMenuOpen] = useState(false);
  const [themeMenuOpen, setThemeMenuOpen] = useState(false);
  const [gitMenuOpen, setGitMenuOpen] = useState(false);
  const rootRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    const onDocClick = (e: MouseEvent) => {
      if (rootRef.current && !rootRef.current.contains(e.target as Node)) {
        setVaultMenuOpen(false);
        setThemeMenuOpen(false);
        setGitMenuOpen(false);
      }
    };
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        setVaultMenuOpen(false);
        setThemeMenuOpen(false);
        setGitMenuOpen(false);
      }
    };
    window.addEventListener('mousedown', onDocClick);
    window.addEventListener('keydown', onKeyDown);
    return () => {
      window.removeEventListener('mousedown', onDocClick);
      window.removeEventListener('keydown', onKeyDown);
    };
  }, []);

  const handleTitleMouseDown = (e: React.MouseEvent<HTMLDivElement>) => {
    if (e.button !== 0) return;
    const target = e.target as HTMLElement;
    if (target.closest('button, input, [data-no-drag="true"]')) return;
    if (e.detail === 2) {
      postNative({ type: 'window:toggle-maximize' });
    } else {
      postNative({ type: 'window:drag' });
    }
  };

  const dirtyCount = git?.changes.length ?? 0;
  const hasConflicts = git?.hasConflicts ?? false;

  return (
    <header
      ref={rootRef}
      onMouseDown={handleTitleMouseDown}
      className="relative z-40 flex h-[38px] shrink-0 items-center justify-between border-b px-2 select-none"
      style={{
        backgroundColor: 'var(--wf-sidebar)',
        borderColor: 'var(--wf-border)',
      }}
    >
      {/* 左侧：品牌标识 + 侧栏折叠 + Vault 切换器 */}
      <div className="flex min-w-0 items-center gap-1.5">
        <button
          type="button"
          onClick={onToggleSidebar}
          title={sidebarCollapsed ? '展开侧边栏 (Ctrl+B)' : '收起侧边栏 (Ctrl+B)'}
          className="flex h-7 w-7 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
          style={{ color: 'var(--wf-text-dim)' }}
        >
          {sidebarCollapsed ? <PanelLeftOpen className="h-4 w-4" /> : <PanelLeftClose className="h-4 w-4" />}
        </button>

        {/* 瓷白朱印矢量徽标（与 app.ico 一致） */}
        <div className="flex items-center gap-1.5 pl-0.5">
          <svg width="19" height="19" viewBox="0 0 64 64" fill="none" className="shrink-0">
            <defs>
              <linearGradient id="wf-logo-tile" x1="6" y1="4" x2="58" y2="60" gradientUnits="userSpaceOnUse">
                <stop offset="0%" stopColor="#FCF9F2" />
                <stop offset="100%" stopColor="#E9DFCF" />
              </linearGradient>
              <linearGradient id="wf-logo-ribbon" x1="36" y1="14" x2="48" y2="38" gradientUnits="userSpaceOnUse">
                <stop offset="0%" stopColor="#EC5236" />
                <stop offset="100%" stopColor="#B92718" />
              </linearGradient>
            </defs>
            <rect x="2" y="2" width="60" height="60" rx="14" fill="url(#wf-logo-tile)" stroke="#D5C9B6" strokeWidth="2" />
            <path d="M13 21.5C13 19.6 14.5 18.2 16.4 18.5L29.5 21C30.9 21.3 32 22.4 32 23.8V45.5C32 45.5 24.5 42.6 15.8 43.4C14.2 43.6 13 42.3 13 40.7V21.5Z" fill="#FFFFFF" stroke="#CFC3B0" strokeWidth="1.8" strokeLinejoin="round" />
            <path d="M51 21.5C51 19.6 49.5 18.2 47.6 18.5L34.5 21C33.1 21.3 32 22.4 32 23.8V45.5C32 45.5 39.5 42.6 48.2 43.4C49.8 43.6 51 42.3 51 40.7V21.5Z" fill="#FAF6EE" stroke="#CFC3B0" strokeWidth="1.8" strokeLinejoin="round" />
            <path d="M37.5 15H45.2C46.3 15 47.2 15.9 47.2 17V35.2C47.2 36.1 46.1 36.6 45.4 36L41.35 32.6L37.3 36C36.6 36.6 35.5 36.1 35.5 35.2V17C35.5 15.9 36.4 15 37.5 15Z" fill="url(#wf-logo-ribbon)" />
          </svg>
          <span className="text-[12.5px] font-semibold tracking-tight" style={{ color: 'var(--wf-text)' }}>
            WebForge
          </span>
        </div>

        <span className="text-[11px] opacity-30" style={{ color: 'var(--wf-text-dim)' }}>/</span>

        {/* Vault 切换胶囊 */}
        <div className="relative" data-no-drag="true">
          <button
            type="button"
            onClick={() => {
              setVaultMenuOpen((v) => !v);
              setThemeMenuOpen(false);
              setGitMenuOpen(false);
            }}
            className="flex max-w-[210px] items-center gap-1.5 rounded-md px-2 py-1 text-[12px] font-medium transition-colors hover:bg-[var(--wf-hover)]"
            style={{ color: vault.isOpen ? 'var(--wf-text)' : 'var(--wf-text-dim)' }}
            title={vault.isOpen ? vault.vaultPath : '打开本地文件夹'}
          >
            <span className="truncate">{vault.isOpen ? vault.vaultName : '打开本地文件夹…'}</span>
            <ChevronDown className="h-3.5 w-3.5 shrink-0 opacity-60" />
          </button>

          {vaultMenuOpen && (
            <div
              className="wf-animate-pop wf-popover-shadow absolute top-full left-0 mt-1.5 w-76 overflow-hidden rounded-xl border p-1.5"
              style={{
                backgroundColor: 'var(--wf-surface)',
                borderColor: 'var(--wf-border-strong)',
              }}
            >
              <button
                type="button"
                onClick={() => {
                  setVaultMenuOpen(false);
                  onPickVault();
                }}
                className="flex w-full items-center gap-2 rounded-lg px-2.5 py-2 text-left text-[12px] transition-colors hover:bg-[var(--wf-hover)]"
              >
                <FolderOpen className="h-4 w-4 shrink-0" style={{ color: 'var(--wf-accent)' }} />
                <span className="flex-1 font-medium">打开其他本地文件夹…</span>
                <kbd className="rounded px-1.5 py-0.5 text-[11px]" style={{ backgroundColor: 'var(--wf-bg)', color: 'var(--wf-text-muted)' }}>Ctrl+O</kbd>
              </button>

              {vault.isOpen && (
                <button
                  type="button"
                  onClick={() => {
                    setVaultMenuOpen(false);
                    onRevealVault();
                  }}
                  className="flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-left text-[12px] transition-colors hover:bg-[var(--wf-hover)]"
                  style={{ color: 'var(--wf-text-dim)' }}
                >
                  <FolderRoot className="h-3.5 w-3.5 shrink-0" />
                  <span>在资源管理器中打开目录</span>
                </button>
              )}

              {recentVaults.length > 0 && (
                <>
                  <div className="my-1.5 border-t" style={{ borderColor: 'var(--wf-border)' }} />
                  <div className="px-2.5 py-1 text-[11px] font-semibold tracking-wider uppercase" style={{ color: 'var(--wf-text-muted)' }}>
                    最近打开的收藏库
                  </div>
                  <div className="max-h-48 overflow-y-auto">
                    {recentVaults.map((vp) => {
                      const active = vault.isOpen && vault.vaultPath.toLowerCase() === vp.toLowerCase();
                      const shortName = vp.split(/[\\/]/).filter(Boolean).pop() || vp;
                      return (
                        <button
                          key={vp}
                          type="button"
                          onClick={() => {
                            setVaultMenuOpen(false);
                            if (!active) onOpenVault(vp);
                          }}
                          className="flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-left transition-colors hover:bg-[var(--wf-hover)]"
                        >
                          <div className="min-w-0 flex-1">
                            <div className="truncate text-[12px] font-medium" style={{ color: active ? 'var(--wf-accent)' : 'var(--wf-text)' }}>
                              {shortName}
                            </div>
                            <div className="truncate text-[11px]" style={{ color: 'var(--wf-text-muted)' }}>
                              {vp}
                            </div>
                          </div>
                          {active && <Check className="h-3.5 w-3.5 shrink-0" style={{ color: 'var(--wf-accent)' }} />}
                        </button>
                      );
                    })}
                  </div>
                </>
              )}
            </div>
          )}
        </div>
      </div>

      {/* 中间：Spotlight 命令面板入口 */}
      <div className="mx-3 flex min-w-0 max-w-[420px] flex-1 justify-center">
        <button
          type="button"
          onClick={onOpenCommandPalette}
          className="flex h-[28px] min-w-0 w-full max-w-[360px] items-center justify-between gap-2 rounded-lg border px-2.5 text-[12px] transition-all hover:border-[var(--wf-border-strong)]"
          style={{
            backgroundColor: 'var(--wf-bg)',
            borderColor: 'var(--wf-border)',
            color: 'var(--wf-text-muted)',
          }}
        >
          <span className="flex items-center gap-1.5 truncate">
            <Search className="h-3.5 w-3.5 shrink-0" />
            <span className="truncate">快速打开页面或命令…</span>
          </span>
          <kbd
            className="shrink-0 rounded px-1.5 py-0.5 text-[10px] font-medium"
            style={{ backgroundColor: 'var(--wf-surface)', color: 'var(--wf-text-dim)' }}
          >
            Ctrl K
          </kbd>
        </button>
      </div>

      {/* 右侧：Git 同步胶囊 + 主题选择器 + 终端开关 + 原生窗口按钮 */}
      <div className="flex shrink-0 items-center gap-1">
        {/* Git 同步胶囊 */}
        {vault.isOpen && (
          <div className="relative" data-no-drag="true">
            <button
              type="button"
              onClick={() => {
                setGitMenuOpen((v) => !v);
                setThemeMenuOpen(false);
                setVaultMenuOpen(false);
              }}
              className="flex h-7 items-center gap-1.5 rounded-md border px-2 text-[11.5px] font-medium transition-colors hover:bg-[var(--wf-hover)]"
              style={{
                borderColor: hasConflicts ? 'var(--wf-error)' : 'var(--wf-border)',
                color: hasConflicts ? 'var(--wf-error)' : 'var(--wf-text-dim)',
                backgroundColor: hasConflicts ? 'color-mix(in srgb, var(--wf-error) 10%, transparent)' : 'transparent',
              }}
              title="Git 同步与版本历史"
            >
              {hasConflicts ? (
                <AlertTriangle className="h-3.5 w-3.5" />
              ) : (
                <GitBranch className="h-3.5 w-3.5" style={{ color: git?.isConfigured ? 'var(--wf-accent)' : 'var(--wf-text-muted)' }} />
              )}
              <span className="max-w-[90px] truncate">
                {git?.isConfigured ? git.currentBranch || git.branch : 'Git 未配置'}
              </span>
              {dirtyCount > 0 && (
                <span
                  className="rounded-full px-1.5 text-[10px] font-semibold"
                  style={{
                    backgroundColor: 'color-mix(in srgb, var(--wf-warning) 12%, transparent)',
                    color: 'var(--wf-warning)',
                  }}
                >
                  {dirtyCount}
                </span>
              )}
              {isSyncing && (
                <span className="h-1.5 w-1.5 animate-pulse rounded-full" style={{ backgroundColor: 'var(--wf-accent)' }} />
              )}
            </button>

            {gitMenuOpen && (
              <div
                className="wf-animate-pop absolute top-full right-0 mt-1.5 w-60 overflow-hidden rounded-xl border p-1.5 shadow-2xl"
                style={{
                  backgroundColor: 'var(--wf-surface)',
                  borderColor: 'var(--wf-border-strong)',
                }}
              >
                <div className="flex items-center justify-between px-2.5 py-1.5 text-[11px]" style={{ color: 'var(--wf-text-muted)' }}>
                  <span>Git 同步</span>
                  <span style={{ color: git?.isConfigured ? 'var(--wf-success)' : 'var(--wf-text-muted)' }}>
                    {git?.isConfigured ? '已关联远端' : '未配置'}
                  </span>
                </div>

                {git?.isConfigured && (
                  <div className="mb-1 grid grid-cols-2 gap-1 px-1">
                    <button
                      type="button"
                      disabled={isSyncing}
                      onClick={() => {
                        setGitMenuOpen(false);
                        onGitPull();
                      }}
                      className="flex items-center justify-center gap-1.5 rounded-lg border px-2 py-1.5 text-[12px] font-medium transition-colors hover:bg-[var(--wf-hover)] disabled:opacity-50"
                      style={{ borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
                    >
                      <ArrowDownToLine className="h-3.5 w-3.5" style={{ color: 'var(--wf-accent)' }} />
                      Pull
                    </button>
                    <button
                      type="button"
                      disabled={isSyncing}
                      onClick={() => {
                        setGitMenuOpen(false);
                        onGitPush();
                      }}
                      className="flex items-center justify-center gap-1.5 rounded-lg border px-2 py-1.5 text-[12px] font-medium transition-colors hover:bg-[var(--wf-hover)] disabled:opacity-50"
                      style={{ borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
                    >
                      <ArrowUpFromLine className="h-3.5 w-3.5" style={{ color: 'var(--wf-success)' }} />
                      Push
                    </button>
                  </div>
                )}

                <button
                  type="button"
                  onClick={() => {
                    setGitMenuOpen(false);
                    onOpenGitModal('changes');
                  }}
                  className="flex w-full items-center justify-between rounded-lg px-2.5 py-1.5 text-[12px] transition-colors hover:bg-[var(--wf-hover)]"
                >
                  <span className="flex items-center gap-2">
                    <GitBranch className="h-3.5 w-3.5" style={{ color: 'var(--wf-warning)' }} />
                    查看变更与提交
                  </span>
                  <span className="text-[12px]" style={{ color: 'var(--wf-text-muted)' }}>
                    {dirtyCount > 0 ? `${dirtyCount} 项` : '干净'}
                  </span>
                </button>

                <button
                  type="button"
                  onClick={() => {
                    setGitMenuOpen(false);
                    onOpenGitModal('history');
                  }}
                  className="flex w-full items-center justify-between rounded-lg px-2.5 py-1.5 text-[12px] transition-colors hover:bg-[var(--wf-hover)]"
                >
                  <span className="flex items-center gap-2">
                    <History className="h-3.5 w-3.5" style={{ color: 'var(--wf-accent-2)' }} />
                    提交历史与 Diff
                  </span>
                  <kbd className="text-[10px]" style={{ color: 'var(--wf-text-muted)' }}>Ctrl+Shift+H</kbd>
                </button>

                <div className="my-1 border-t" style={{ borderColor: 'var(--wf-border)' }} />

                <button
                  type="button"
                  onClick={() => {
                    setGitMenuOpen(false);
                    onOpenGitModal('config');
                  }}
                  className="flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-[12px] transition-colors hover:bg-[var(--wf-hover)]"
                  style={{ color: 'var(--wf-text-dim)' }}
                >
                  配置远程仓库与 Token…
                </button>
              </div>
            )}
          </div>
        )}

        {/* 主题调色板 Popover */}
        <div className="relative" data-no-drag="true">
          <button
            type="button"
            onClick={() => {
              setThemeMenuOpen((v) => !v);
              setVaultMenuOpen(false);
              setGitMenuOpen(false);
            }}
            title={`切换主题（当前：${activeTheme.name}）`}
            className="flex h-7 w-7 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
            style={{ color: 'var(--wf-text-dim)' }}
          >
            <Palette className="h-4 w-4" />
          </button>

          {themeMenuOpen && (
            <div
              className="wf-animate-pop wf-popover-shadow absolute top-full right-0 mt-1.5 max-h-[78vh] w-[360px] overflow-y-auto rounded-xl border p-2.5"
              style={{
                backgroundColor: 'var(--wf-surface)',
                borderColor: 'var(--wf-border-strong)',
              }}
            >
              {[
                { label: `浅色阅读 (${LIGHT_THEMES.length})`, icon: Sun, list: LIGHT_THEMES },
                { label: `深色沉浸 (${DARK_THEMES.length})`, icon: Moon, list: DARK_THEMES },
              ].map((group, gi) => {
                const GroupIcon = group.icon;
                return (
                  <div key={group.label} className={gi > 0 ? 'mt-2.5 border-t pt-2.5' : ''} style={{ borderColor: 'var(--wf-border)' }}>
                    <div className="mb-1.5 flex items-center gap-1.5 px-1 text-[11px] font-semibold tracking-wide" style={{ color: 'var(--wf-text-muted)' }}>
                      <GroupIcon className="h-3 w-3" />
                      <span>{group.label}</span>
                    </div>
                    <div className="grid grid-cols-2 gap-1.5">
                      {group.list.map((t) => {
                        const selected = t.id === activeTheme.id;
                        return (
                          <button
                            key={t.id}
                            type="button"
                            onClick={() => {
                              onSelectTheme(t.id);
                              setThemeMenuOpen(false);
                            }}
                            className="flex items-center gap-2 rounded-lg border px-2 py-1.5 text-left transition-all hover:border-[var(--wf-accent)]"
                            style={{
                              backgroundColor: selected ? 'var(--wf-accent-soft)' : 'var(--wf-bg)',
                              borderColor: selected ? 'var(--wf-accent)' : 'var(--wf-border)',
                            }}
                          >
                            {/* 迷你窗口配色缩略图 */}
                            <span
                              className="relative flex h-6 w-8 shrink-0 overflow-hidden rounded border"
                              style={{ backgroundColor: t.vars.bg, borderColor: t.vars.borderStrong }}
                            >
                              <span className="h-full w-2.5 shrink-0" style={{ backgroundColor: t.vars.sidebar }} />
                              <span className="flex flex-1 flex-col justify-between p-1">
                                <span className="h-1 w-3 rounded-full" style={{ backgroundColor: t.vars.accent }} />
                                <span className="h-0.5 w-full rounded-full opacity-55" style={{ backgroundColor: t.vars.textMuted }} />
                              </span>
                            </span>
                            <div className="min-w-0 flex-1">
                              <div className="truncate text-[11.5px] font-semibold" style={{ color: selected ? 'var(--wf-accent)' : 'var(--wf-text)' }}>
                                {t.name}
                              </div>
                              <div className="truncate text-[10px]" style={{ color: 'var(--wf-text-muted)' }}>
                                {t.subtitle}
                              </div>
                            </div>
                            {selected && <Check className="h-3 w-3 shrink-0" style={{ color: 'var(--wf-accent)' }} />}
                          </button>
                        );
                      })}
                    </div>
                  </div>
                );
              })}
            </div>
          )}
        </div>

        {/* 终端面板切换 */}
        <button
          type="button"
          onClick={onToggleTerminal}
          title="切换集成终端 (Ctrl+`)"
          aria-label="切换集成终端"
          className="flex h-7 w-7 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
          style={{
            color: terminalOpen ? 'var(--wf-accent)' : 'var(--wf-text-dim)',
            backgroundColor: terminalOpen ? 'var(--wf-accent-soft)' : 'transparent',
          }}
        >
          <Terminal className="h-4 w-4" />
        </button>

        {/* 设置与快捷键 */}
        <button
          type="button"
          onClick={onOpenSettings}
          title="偏好设置与快捷键 (Ctrl+,)"
          aria-label="偏好设置与快捷键"
          className="flex h-7 w-7 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
          style={{ color: 'var(--wf-text-dim)' }}
        >
          <Settings className="h-4 w-4" />
        </button>

        {/* 分隔竖线 */}
        <div className="mx-1 h-4 w-[1px]" style={{ backgroundColor: 'var(--wf-border)' }} />

        {/* 原生 Windows 窗口控制按钮 */}
        <div className="flex items-center -mr-2">
          <button
            type="button"
            onClick={() => postNative({ type: 'window:minimize' })}
            title="最小化"
            className="flex h-[38px] w-[42px] items-center justify-center transition-colors hover:bg-[var(--wf-hover)]"
            style={{ color: 'var(--wf-text-dim)' }}
          >
            <Minus className="h-3.5 w-3.5" />
          </button>
          <button
            type="button"
            onClick={() => postNative({ type: 'window:toggle-maximize' })}
            title={isMaximized ? '还原' : '最大化'}
            className="flex h-[38px] w-[42px] items-center justify-center transition-colors hover:bg-[var(--wf-hover)]"
            style={{ color: 'var(--wf-text-dim)' }}
          >
            {isMaximized ? <Copy className="h-3 w-3" /> : <Square className="h-3 w-3" />}
          </button>
          <button
            type="button"
            onClick={() => postNative({ type: 'window:close' })}
            title="关闭"
            className="flex h-[38px] w-[42px] items-center justify-center transition-colors hover:bg-[#e81123] hover:text-white"
            style={{ color: 'var(--wf-text-dim)' }}
          >
            <X className="h-3.5 w-3.5" />
          </button>
        </div>
      </div>
    </header>
  );
};
