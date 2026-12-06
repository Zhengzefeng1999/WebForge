import React, { useEffect, useState } from 'react';
import {
  AlertTriangle,
  ArrowDownToLine,
  ArrowUpFromLine,
  CheckCircle2,
  GitBranch,
  GitCommitHorizontal,
  History,
  Lock,
  RotateCcw,
  Settings2,
  ShieldAlert,
  X,
} from 'lucide-react';
import type { GitCommitDetail, GitLogEntry, GitOverview, VaultSnapshot } from '../types';
import { api } from '../api';
import { ConfirmModal } from './Overlays';

interface GitModalProps {
  open: boolean;
  initialTab: 'changes' | 'history' | 'config';
  vault: VaultSnapshot;
  git: GitOverview | null;
  isSyncing: boolean;
  onClose: () => void;
  onOpenConflict?: (path: string) => void;
  onGitUpdated: (overview: GitOverview, vault?: VaultSnapshot) => void;
  onPull: () => Promise<void>;
  onPush: () => Promise<void>;
  onNotify: (kind: 'info' | 'success' | 'warning' | 'error', title: string, detail?: string) => void;
}

const QUICK_MESSAGES = ['更新收藏页面', '新增网页收藏', '整理目录与标签', '修复页面排版'];

export const GitModal: React.FC<GitModalProps> = ({
  open,
  initialTab,
  vault,
  git,
  isSyncing,
  onClose,
  onOpenConflict,
  onGitUpdated,
  onPull,
  onPush,
  onNotify,
}) => {
  const [tab, setTab] = useState<'changes' | 'history' | 'config'>(initialTab);

  // Changes & Commit
  const [commitMsg, setCommitMsg] = useState('');
  const [committing, setCommitting] = useState(false);
  const [selectedChangePath, setSelectedChangePath] = useState<string | null>(null);
  const [changeDiff, setChangeDiff] = useState('');
  const [mergingAction, setMergingAction] = useState(false);
  const [confirmAbort, setConfirmAbort] = useState(false);

  // History
  const [commits, setCommits] = useState<GitLogEntry[]>([]);
  const [loadingLog, setLoadingLog] = useState(false);
  const [selectedCommitDetail, setSelectedCommitDetail] = useState<GitCommitDetail | null>(null);

  // Config form
  const [remoteUrl, setRemoteUrl] = useState('');
  const [token, setToken] = useState('');
  const [branch, setBranch] = useState('main');
  const [authorName, setAuthorName] = useState('WebForge');
  const [authorEmail, setAuthorEmail] = useState('webforge@local');
  const [autoCommit, setAutoCommit] = useState(true);
  const [autoCommitDelay, setAutoCommitDelay] = useState(5);
  const [autoPull, setAutoPull] = useState(true);
  const [allowProxyTls, setAllowProxyTls] = useState(false);
  const [savingConfig, setSavingConfig] = useState(false);

  useEffect(() => {
    if (!open) return;
    setTab(initialTab);
    void refreshOverview();
  }, [open, initialTab]);

  useEffect(() => {
    if (!git) return;
    setRemoteUrl(git.remoteUrl || '');
    setBranch(git.branch || 'main');
    setAuthorName(git.authorName || 'WebForge');
    setAuthorEmail(git.authorEmail || 'webforge@local');
    setAutoCommit(vault.autoCommit);
    setAutoCommitDelay(vault.autoCommitDelaySeconds || 5);
    setAutoPull(vault.autoPullOnStartup);
    setAllowProxyTls((git.insecureTlsHosts?.length ?? 0) > 0);
    setToken('');
  }, [git, open]);

  const refreshOverview = async () => {
    try {
      const ov = await api.gitOverview();
      onGitUpdated(ov);
      if (ov.changes.length > 0 && !selectedChangePath) {
        void loadFileDiff(ov.changes[0].filePath);
      }
    } catch {
      // ignore
    }
  };

  useEffect(() => {
    if (open && tab === 'history') {
      setLoadingLog(true);
      api
        .gitLog(80)
        .then((res) => {
          setCommits(res.commits);
          if (res.commits.length > 0) {
            void loadCommitDetail(res.commits[0].sha);
          }
        })
        .catch(() => setCommits([]))
        .finally(() => setLoadingLog(false));
    }
  }, [open, tab]);

  const loadFileDiff = async (path: string) => {
    setSelectedChangePath(path);
    try {
      const res = await api.gitDiff(path);
      setChangeDiff(res.diff || '(新文件或二进制内容无文本 Diff)');
    } catch {
      setChangeDiff('');
    }
  };

  const loadCommitDetail = async (sha: string) => {
    try {
      const detail = await api.gitCommitDetail(sha);
      setSelectedCommitDetail(detail);
    } catch {
      setSelectedCommitDetail(null);
    }
  };

  const handleCommit = async () => {
    if (committing || mergingAction || git?.hasConflicts) return;

    const msg = commitMsg.trim();
    if (!msg) {
      onNotify('warning', '请输入提交说明');
      return;
    }
    setCommitting(true);
    try {
      const res = await api.gitCommit(msg);
      onGitUpdated(res.overview);
      if (res.success) {
        setCommitMsg('');
        setChangeDiff('');
        setSelectedChangePath(null);
        onNotify('success', res.message);
      } else {
        onNotify('error', res.message);
      }
    } catch (e) {
      onNotify('error', '提交失败', (e as Error).message);
    } finally {
      setCommitting(false);
    }
  };

  const handleAbortMerge = async () => {
    setMergingAction(true);
    try {
      const res = await api.gitAbortMerge();
      onGitUpdated(res.overview, res.vault);
      onNotify(res.success ? 'success' : 'error', res.message);
    } catch (e) {
      onNotify('error', '放弃合并失败', (e as Error).message);
    } finally {
      setMergingAction(false);
    }
  };

  const handleResolveConflict = async (path: string) => {
    setMergingAction(true);
    try {
      const res = await api.gitResolveConflict(path);
      onGitUpdated(res.overview);
      onNotify(res.success ? 'success' : 'warning', res.message);
      if (res.success && selectedChangePath === path) void loadFileDiff(path);
    } catch (e) {
      onNotify('error', '标记冲突失败', (e as Error).message);
    } finally {
      setMergingAction(false);
    }
  };

  const handleSaveConfig = async () => {
    if (!remoteUrl.trim()) {
      onNotify('warning', '请填写远程 Git 仓库地址');
      return;
    }
    if (!token.trim() && !git?.hasSavedToken) {
      onNotify('warning', '首次配置请填写 Personal Access Token');
      return;
    }

    let host = 'github.com';
    try {
      host = new URL(remoteUrl.trim()).hostname || 'github.com';
    } catch {
      // fallback
    }

    setSavingConfig(true);
    try {
      const res = await api.gitSaveConfig({
        remoteUrl: remoteUrl.trim(),
        token: token.trim() || undefined,
        branch: branch.trim() || 'main',
        authorName: authorName.trim() || 'WebForge',
        authorEmail: authorEmail.trim() || 'webforge@local',
        autoCommit,
        autoCommitDelaySeconds: autoCommitDelay,
        autoPullOnStartup: autoPull,
        insecureTlsHosts: allowProxyTls ? [host] : [],
      });
      onGitUpdated(res.overview);
      setToken('');
      onNotify('success', 'Git 同步配置已保存');
      setTab('changes');
    } catch (e) {
      onNotify('error', '保存配置失败', (e as Error).message);
    } finally {
      setSavingConfig(false);
    }
  };

  const renderDiffLines = (diff: string) => {
    if (!diff) {
      return (
        <div className="p-6 text-center text-[12px]" style={{ color: 'var(--wf-text-muted)' }}>
          选择左侧文件查看变更内容
        </div>
      );
    }
    return (
      <pre className="p-3 font-mono text-[11.5px] leading-[1.6] whitespace-pre-wrap break-all">
        {diff.split('\n').map((line, i) => {
          let cls = '';
          if (line.startsWith('+') && !line.startsWith('+++')) cls = 'wf-diff-add';
          else if (line.startsWith('-') && !line.startsWith('---')) cls = 'wf-diff-del';
          else if (line.startsWith('@@')) cls = 'wf-diff-hunk';
          return (
            <div key={i} className={`px-1.5 ${cls}`}>
              {line || ' '}
            </div>
          );
        })}
      </pre>
    );
  };

  useEffect(() => {
    if (!open) return;
    const onEsc = (e: KeyboardEvent) => {
      if (e.key === 'Escape' && !confirmAbort) {
        e.preventDefault();
        onClose();
      }
    };
    window.addEventListener('keydown', onEsc);
    return () => window.removeEventListener('keydown', onEsc);
  }, [open, confirmAbort, onClose]);

  if (!open) return null;

  return (
    <div
      className="fixed inset-0 z-50 flex items-center justify-center bg-black/55 p-6 backdrop-blur-sm"
      onMouseDown={(e) => {
        if (e.target === e.currentTarget) onClose();
      }}
    >
      <div
        className="wf-animate-pop flex h-[600px] max-h-[86vh] w-[900px] max-w-[94vw] flex-col overflow-hidden rounded-2xl border shadow-2xl"
        style={{
          backgroundColor: 'var(--wf-surface)',
          borderColor: 'var(--wf-border-strong)',
        }}
      >
        {/* 顶部栏 */}
        <div
          className="flex h-[48px] shrink-0 items-center justify-between border-b px-4"
          style={{ backgroundColor: 'var(--wf-sidebar)', borderColor: 'var(--wf-border)' }}
        >
          <div className="flex items-center gap-3">
            <div className="flex items-center gap-2 font-semibold">
              <GitBranch className="h-4 w-4" style={{ color: 'var(--wf-accent)' }} />
              <span>Git 同步工作台</span>
            </div>

            <div className="flex items-center rounded-lg p-0.5 text-[12px]" style={{ backgroundColor: 'var(--wf-bg)' }}>
              {(
                [
                  { id: 'changes', label: `变更 (${git?.changes.length ?? 0})`, icon: GitCommitHorizontal },
                  { id: 'history', label: '提交历史', icon: History },
                  { id: 'config', label: '同步设置', icon: Settings2 },
                ] as const
              ).map((t) => {
                const Icon = t.icon;
                const active = tab === t.id;
                return (
                  <button
                    key={t.id}
                    type="button"
                    onClick={() => setTab(t.id)}
                    className="flex items-center gap-1.5 rounded-md px-3 py-1 font-medium transition-colors"
                    style={{
                      backgroundColor: active ? 'var(--wf-surface)' : 'transparent',
                      color: active ? 'var(--wf-text)' : 'var(--wf-text-muted)',
                    }}
                  >
                    <Icon className="h-3.5 w-3.5" />
                    {t.label}
                  </button>
                );
              })}
            </div>
          </div>

          <div className="flex items-center gap-2">
            {git?.isConfigured && (
              <>
                <button
                  type="button"
                  disabled={isSyncing || git.mergeInProgress}
                  onClick={() => void onPull()}
                  className="flex items-center gap-1.5 rounded-lg border px-2.5 py-1 text-[12px] font-medium transition-colors hover:bg-[var(--wf-hover)] disabled:opacity-50"
                  style={{ borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
                >
                  <ArrowDownToLine className="h-3.5 w-3.5" style={{ color: 'var(--wf-accent)' }} />
                  Pull
                </button>
                <button
                  type="button"
                  disabled={isSyncing || git.mergeInProgress}
                  onClick={() => void onPush()}
                  className="flex items-center gap-1.5 rounded-lg border px-2.5 py-1 text-[12px] font-medium transition-colors hover:bg-[var(--wf-hover)] disabled:opacity-50"
                  style={{ borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
                >
                  <ArrowUpFromLine className="h-3.5 w-3.5" style={{ color: 'var(--wf-success)' }} />
                  Push
                </button>
              </>
            )}
            <button
              type="button"
              onClick={onClose}
              className="flex h-7 w-7 items-center justify-center rounded-lg hover:bg-[var(--wf-hover)]"
              style={{ color: 'var(--wf-text-dim)' }}
            >
              <X className="h-4 w-4" />
            </button>
          </div>
        </div>

        {/* 安全警告：如果检测到 .webforge/ 被历史跟踪或冲突 */}
        {git && (git.hasConflicts || git.mergeInProgress || git.trackedLocalStateFiles.length > 0 || git.sourceRepoGuardMessage) && (
          <div className="space-y-1.5 border-b px-4 py-2.5" style={{ borderColor: 'var(--wf-border)', backgroundColor: 'var(--wf-bg)' }}>
            {git.mergeInProgress && (
              <div className="space-y-1.5 rounded-lg border px-3 py-2 text-[12px]" style={{ borderColor: 'var(--wf-warning)', color: 'var(--wf-text)' }}>
                <div className="flex items-center justify-between gap-3">
                  <span className="flex items-center gap-2">
                    <AlertTriangle className="h-4 w-4 shrink-0" style={{ color: 'var(--wf-warning)' }} />
                    {git.hasConflicts
                      ? `还有 ${git.conflictedFiles.length} 个文件冲突。修改并保存后，逐个标记为已解决。`
                      : '冲突已全部解决。请检查暂存的变更，然后提交合并。'}
                  </span>
                  <button
                    type="button"
                    disabled={mergingAction || committing}
                    onClick={() => setConfirmAbort(true)}
                    className="flex shrink-0 items-center gap-1 rounded-md px-2.5 py-1 text-[11.5px] font-semibold text-white disabled:opacity-50"
                    style={{ backgroundColor: 'var(--wf-error)' }}
                  >
                    <RotateCcw className="h-3 w-3" /> 放弃合并
                  </button>
                </div>
                {git.conflictedFiles.length > 0 && (
                  <ul className="max-h-28 space-y-1 overflow-y-auto">
                    {git.conflictedFiles.map((path) => (
                      <li key={path} className="flex items-center justify-between gap-2">
                        <span className="truncate font-mono" title={path}>{path}</span>
                        <div className="flex shrink-0 gap-1">
                          {onOpenConflict && /\.html?$/i.test(path) && (
                            <button type="button" className="rounded border px-2 py-1 hover:bg-[var(--wf-hover)]" onClick={() => onOpenConflict(path)}>
                              打开编辑器
                            </button>
                          )}
                          <button
                            type="button"
                            disabled={mergingAction}
                            className="rounded border px-2 py-1 hover:bg-[var(--wf-hover)] disabled:opacity-50"
                            onClick={() => void handleResolveConflict(path)}
                          >
                            标记为已解决
                          </button>
                        </div>
                      </li>
                    ))}
                  </ul>
                )}
              </div>
            )}
            {git.hasConflicts && !git.mergeInProgress && (
              <div role="status" style={{ color: 'var(--wf-warning)' }}>当前 Git 操作存在冲突，请在终端处理。</div>
            )}
            {git.trackedLocalStateFiles.length > 0 && (
              <div className="flex items-center gap-2 rounded-lg border px-3 py-1.5 text-[11.5px]" style={{ borderColor: 'var(--wf-warning)', color: 'var(--wf-warning)' }}>
                <ShieldAlert className="h-4 w-4 shrink-0" />
                <span>
                  安全提示：检测到历史提交中跟踪了本地状态文件（{git.trackedLocalStateFiles.join(', ')}）。WebForge 会在下次提交时自动移出跟踪，避免凭据泄露。
                </span>
              </div>
            )}
            {git.sourceRepoGuardMessage && (
              <div className="flex items-center gap-2 rounded-lg border px-3 py-1.5 text-[11.5px]" style={{ borderColor: 'var(--wf-warning)', color: 'var(--wf-warning)' }}>
                <ShieldAlert className="h-4 w-4 shrink-0" />
                <span>{git.sourceRepoGuardMessage}</span>
              </div>
            )}
          </div>
        )}

        {/* 主体区域 */}
        {tab === 'changes' && (
          <div className="grid min-h-0 flex-1 grid-cols-12">
            {/* 左：变更文件 + 提交框 */}
            <div className="col-span-5 flex min-h-0 flex-col border-r" style={{ borderColor: 'var(--wf-border)' }}>
              <div className="min-h-0 flex-1 overflow-y-auto p-3">
                <div className="mb-2 flex items-center justify-between text-[11px] font-medium" style={{ color: 'var(--wf-text-muted)' }}>
                  <span>工作区变更 ({git?.changes.length ?? 0})</span>
                  <span>分支：{git?.currentBranch || git?.branch || '—'}</span>
                </div>
                {!git || git.changes.length === 0 ? (
                  <div className="flex flex-col items-center justify-center py-14 text-center" style={{ color: 'var(--wf-text-muted)' }}>
                    <CheckCircle2 className="mb-2 h-7 w-7" style={{ color: 'var(--wf-success)' }} />
                    <div className="text-[12.5px] font-medium" style={{ color: 'var(--wf-text)' }}>工作区干净</div>
                    <div className="mt-0.5 text-[11px]">所有修改都已提交</div>
                  </div>
                ) : (
                  <div className="space-y-1">
                    {git.changes.map((c) => {
                      const active = selectedChangePath === c.filePath;
                      const badgeColor =
                        c.statusCode === 'A' || c.statusCode === '?'
                          ? 'var(--wf-success)'
                          : c.statusCode === 'D' || c.statusCode === 'U'
                          ? 'var(--wf-error)'
                          : 'var(--wf-warning)';
                      return (
                        <button
                          key={c.filePath}
                          type="button"
                          onClick={() => void loadFileDiff(c.filePath)}
                          className="flex w-full items-center gap-2 rounded-lg px-2.5 py-1.5 text-left text-[12px] transition-colors hover:bg-[var(--wf-hover)]"
                          style={{ backgroundColor: active ? 'var(--wf-accent-soft)' : 'transparent' }}
                        >
                          <span
                            className="flex h-4 w-4 shrink-0 items-center justify-center rounded font-mono text-[10px] font-bold"
                            style={{ backgroundColor: `color-mix(in srgb, ${badgeColor} 18%, transparent)`, color: badgeColor }}
                          >
                            {c.statusCode}
                          </span>
                          <span className="truncate font-mono text-[11.5px]">{c.filePath}</span>
                          {git.mergeInProgress && c.statusCode !== 'U' && (
                            <span className="ml-auto shrink-0 text-[10px]" style={{ color: 'var(--wf-text-muted)' }}>
                              {c.isStaged ? '已暂存' : '仅工作区'}
                            </span>
                          )}
                        </button>
                      );
                    })}
                  </div>
                )}
              </div>

              {/* 提交表单 */}
              <div className="space-y-2 border-t p-3" style={{ borderColor: 'var(--wf-border)', backgroundColor: 'var(--wf-sidebar)' }}>
                <div className="flex flex-wrap gap-1">
                  {QUICK_MESSAGES.map((qm) => (
                    <button
                      key={qm}
                      type="button"
                      onClick={() => setCommitMsg(qm)}
                      className="rounded-md border px-2 py-0.5 text-[10.5px] transition-colors hover:border-[var(--wf-accent)]"
                      style={{ borderColor: 'var(--wf-border)', color: 'var(--wf-text-dim)' }}
                    >
                      {qm}
                    </button>
                  ))}
                </div>
                <textarea
                  rows={2}
                  value={commitMsg}
                  onChange={(e) => setCommitMsg(e.target.value)}
                  onKeyDown={(e) => {
                    if (e.ctrlKey && e.key === 'Enter') void handleCommit();
                  }}
                  placeholder="输入提交信息（Ctrl+Enter 快速提交）…"
                  className="w-full resize-none rounded-lg border px-2.5 py-1.5 text-[12px] outline-none focus:border-[var(--wf-accent)]"
                  style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
                />
                <button
                  type="button"
                  disabled={committing || mergingAction || git?.hasConflicts || (!git?.mergeInProgress && !git?.changes.length)}
                  onClick={() => void handleCommit()}
                  className="w-full rounded-lg py-2 text-[12.5px] font-semibold transition-opacity hover:opacity-90 disabled:opacity-40"
                  style={{ backgroundColor: 'var(--wf-accent)', color: 'var(--wf-accent-fg)' }}
                >
                  {committing ? '正在提交…' : git?.mergeInProgress ? '提交合并' : '提交全部变更 (Commit)'}
                </button>
              </div>
            </div>

            {/* 右：Diff 预览 */}
            <div className="col-span-7 flex min-h-0 flex-col" style={{ backgroundColor: 'var(--wf-bg)' }}>
              <div className="border-b px-3 py-2 font-mono text-[11px]" style={{ borderColor: 'var(--wf-border)', color: 'var(--wf-text-dim)' }}>
                {selectedChangePath ? `Diff · ${selectedChangePath}` : '变更 Diff 预览'}
              </div>
              <div className="min-h-0 flex-1 overflow-auto">{renderDiffLines(changeDiff)}</div>
            </div>
          </div>
        )}

        {tab === 'history' && (
          <div className="grid min-h-0 flex-1 grid-cols-12">
            <div className="col-span-5 min-h-0 overflow-y-auto border-r p-2" style={{ borderColor: 'var(--wf-border)' }}>
              {loadingLog ? (
                <div className="py-10 text-center text-[12px]" style={{ color: 'var(--wf-text-muted)' }}>加载提交历史…</div>
              ) : commits.length === 0 ? (
                <div className="py-10 text-center text-[12px]" style={{ color: 'var(--wf-text-muted)' }}>暂无提交记录</div>
              ) : (
                <div className="space-y-1">
                  {commits.map((c) => {
                    const active = selectedCommitDetail?.sha === c.sha;
                    return (
                      <button
                        key={c.sha}
                        type="button"
                        onClick={() => void loadCommitDetail(c.sha)}
                        className="w-full rounded-lg p-2.5 text-left transition-colors hover:bg-[var(--wf-hover)]"
                        style={{ backgroundColor: active ? 'var(--wf-accent-soft)' : 'transparent' }}
                      >
                        <div className="truncate text-[12.5px] font-medium" style={{ color: active ? 'var(--wf-accent)' : 'var(--wf-text)' }}>
                          {c.message}
                        </div>
                        <div className="mt-1 flex items-center justify-between text-[10.5px]" style={{ color: 'var(--wf-text-muted)' }}>
                          <span className="font-mono">{c.shortSha} · {c.author}</span>
                          <span>{c.whenDisplay}</span>
                        </div>
                      </button>
                    );
                  })}
                </div>
              )}
            </div>

            <div className="col-span-7 flex min-h-0 flex-col" style={{ backgroundColor: 'var(--wf-bg)' }}>
              {selectedCommitDetail ? (
                <>
                  <div className="space-y-1.5 border-b p-3" style={{ borderColor: 'var(--wf-border)', backgroundColor: 'var(--wf-sidebar)' }}>
                    <div className="text-[13px] font-semibold">{selectedCommitDetail.message}</div>
                    <div className="flex flex-wrap items-center gap-3 text-[11px]" style={{ color: 'var(--wf-text-muted)' }}>
                      <span className="font-mono">{selectedCommitDetail.shortSha}</span>
                      <span>{selectedCommitDetail.author}</span>
                      <span>{selectedCommitDetail.whenDisplay}</span>
                      <span>变更 {selectedCommitDetail.files.length} 个文件</span>
                    </div>
                    <div className="flex flex-wrap gap-1.5 pt-1">
                      {selectedCommitDetail.files.slice(0, 12).map((f) => (
                        <span
                          key={f.path}
                          className="rounded border px-1.5 py-0.5 font-mono text-[10.5px]"
                          style={{ borderColor: 'var(--wf-border)', backgroundColor: 'var(--wf-bg)' }}
                        >
                          {f.path}{' '}
                          <span style={{ color: 'var(--wf-success)' }}>+{f.linesAdded}</span>{' '}
                          <span style={{ color: 'var(--wf-error)' }}>-{f.linesDeleted}</span>
                        </span>
                      ))}
                    </div>
                  </div>
                  <div className="min-h-0 flex-1 overflow-auto">
                    {renderDiffLines(selectedCommitDetail.diffPatch)}
                  </div>
                </>
              ) : (
                <div className="flex flex-1 items-center justify-center text-[12px]" style={{ color: 'var(--wf-text-muted)' }}>
                  点击左侧任意提交查看详细改动
                </div>
              )}
            </div>
          </div>
        )}

        {tab === 'config' && (
          <div className="min-h-0 flex-1 overflow-y-auto p-6">
            <div className="mx-auto max-w-[540px] space-y-4">
              <div>
                <label className="mb-1.5 block text-[12px] font-medium">远程 Git 仓库地址 (GitHub / GitLab / Gitea)</label>
                <input
                  value={remoteUrl}
                  onChange={(e) => setRemoteUrl(e.target.value)}
                  placeholder="https://github.com/username/my-webforge-vault.git"
                  className="w-full rounded-lg border px-3 py-2 text-[12.5px] outline-none focus:border-[var(--wf-accent)]"
                  style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
                />
              </div>

              <div className="grid grid-cols-2 gap-3">
                <div>
                  <label className="mb-1.5 block text-[12px] font-medium">分支名</label>
                  <input
                    value={branch}
                    onChange={(e) => setBranch(e.target.value)}
                    placeholder="main"
                    className="w-full rounded-lg border px-3 py-2 text-[12.5px] outline-none focus:border-[var(--wf-accent)]"
                    style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
                  />
                </div>
                <div>
                  <label className="mb-1.5 flex items-center gap-1.5 text-[12px] font-medium">
                    <Lock className="h-3.5 w-3.5" style={{ color: 'var(--wf-success)' }} />
                    Personal Access Token
                  </label>
                  <input
                    type="password"
                    value={token}
                    onChange={(e) => setToken(e.target.value)}
                    placeholder={git?.hasSavedToken ? '已加密保存（留空保持不变）' : 'ghp_xxxxxxxxxxxx'}
                    className="w-full rounded-lg border px-3 py-2 text-[12.5px] outline-none focus:border-[var(--wf-accent)]"
                    style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
                  />
                </div>
              </div>

              <div className="grid grid-cols-2 gap-3">
                <div>
                  <label className="mb-1.5 block text-[12px] font-medium">提交作者名</label>
                  <input
                    value={authorName}
                    onChange={(e) => setAuthorName(e.target.value)}
                    className="w-full rounded-lg border px-3 py-2 text-[12.5px] outline-none focus:border-[var(--wf-accent)]"
                    style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
                  />
                </div>
                <div>
                  <label className="mb-1.5 block text-[12px] font-medium">提交邮箱</label>
                  <input
                    value={authorEmail}
                    onChange={(e) => setAuthorEmail(e.target.value)}
                    className="w-full rounded-lg border px-3 py-2 text-[12.5px] outline-none focus:border-[var(--wf-accent)]"
                    style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)', color: 'var(--wf-text)' }}
                  />
                </div>
              </div>

              <div className="space-y-2.5 rounded-xl border p-3.5" style={{ backgroundColor: 'var(--wf-bg)', borderColor: 'var(--wf-border)' }}>
                <label className="flex cursor-pointer items-center justify-between text-[12.5px]">
                  <span>文件改动后自动提交（本地 Commit，间隔 {autoCommitDelay}s）</span>
                  <input
                    type="checkbox"
                    checked={autoCommit}
                    onChange={(e) => setAutoCommit(e.target.checked)}
                    className="h-4 w-4 accent-[var(--wf-accent)]"
                  />
                </label>

                <label className="flex cursor-pointer items-center justify-between text-[12.5px]">
                  <span>打开 Vault 时自动从远程 Pull</span>
                  <input
                    type="checkbox"
                    checked={autoPull}
                    onChange={(e) => setAutoPull(e.target.checked)}
                    className="h-4 w-4 accent-[var(--wf-accent)]"
                  />
                </label>

                <label className="flex cursor-pointer items-start justify-between gap-3 pt-1 text-[12px]" style={{ color: 'var(--wf-text-dim)' }}>
                  <span>
                    本机代理兼容：允许当前远程主机跳过 TLS 吊销检查（SteamTools / Clash / Fiddler 中间人证书场景）
                  </span>
                  <input
                    type="checkbox"
                    checked={allowProxyTls}
                    onChange={(e) => setAllowProxyTls(e.target.checked)}
                    className="mt-0.5 h-4 w-4 shrink-0 accent-[var(--wf-accent)]"
                  />
                </label>
              </div>

              <div className="flex justify-end gap-2 pt-2">
                <button
                  type="button"
                  onClick={onClose}
                  className="rounded-lg border px-4 py-2 text-[12.5px] hover:bg-[var(--wf-hover)]"
                  style={{ borderColor: 'var(--wf-border)' }}
                >
                  取消
                </button>
                <button
                  type="button"
                  disabled={savingConfig}
                  onClick={() => void handleSaveConfig()}
                  className="rounded-lg px-5 py-2 text-[12.5px] font-semibold transition-opacity hover:opacity-90 disabled:opacity-50"
                  style={{ backgroundColor: 'var(--wf-accent)', color: 'var(--wf-accent-fg)' }}
                >
                  {savingConfig ? '保存中…' : '保存 Git 配置'}
                </button>
              </div>
            </div>
          </div>
        )}
      </div>
      <ConfirmModal
        state={confirmAbort ? {
          title: '放弃本次合并？',
          message: '此次合并带来的变更及已保存的冲突处理会撤销。其他文件中的本地修改和未跟踪文件会保留。',
          danger: true,
          primaryLabel: '放弃合并',
          onPrimary: handleAbortMerge,
        } : null}
        onClose={() => setConfirmAbort(false)}
      />
    </div>
  );
};
