import { useEffect, useRef, useState } from 'react';
import { ArrowDownToLine, Loader2 } from 'lucide-react';
import { api } from '../api';
import type { UpdateInfo } from '../types';

interface UpdateDialogProps {
  currentVersion: string;
  installVersion?: string;
  onClose: () => void;
  onInstall: (version: string) => void;
  onCheckAgain: () => void;
  onBeforeApply: () => void;
}

export function UpdateDialog({ currentVersion, installVersion, onClose, onInstall, onCheckAgain, onBeforeApply }: UpdateDialogProps) {
  const dialogRef = useRef<HTMLDialogElement>(null);
  const applyingRef = useRef(false);
  const [status, setStatus] = useState(installVersion ? 'downloading' : 'checking');
  const [info, setInfo] = useState<UpdateInfo | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const dialog = dialogRef.current;
    if (!dialog || dialog.open) return;
    dialog.showModal();
    return () => dialog.close();
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    const run = async () => {
      try {
        if (!installVersion) {
          setError(null);
          setStatus('checking');
          const result = await api.checkForUpdates(controller.signal);
          if (controller.signal.aborted) return;
          setInfo(result);
          setStatus('checked');
          return;
        }

        const result = await api.downloadUpdate(installVersion, controller.signal);
        if (controller.signal.aborted) return;
        onBeforeApply();
        applyingRef.current = true;
        setStatus('restarting');
        await api.installUpdate(result.id);
      } catch (err) {
        if (controller.signal.aborted) return;
        applyingRef.current = false;
        setStatus('failed');
        setError(err instanceof Error ? err.message : '更新未完成，请重新检查。');
      }
    };
    void run();
    return () => controller.abort();
  }, [attempt, installVersion, onBeforeApply]);

  const busy = status === 'checking' || status === 'downloading' || status === 'restarting';
  const releaseUrl = info?.releaseUrl ?? 'https://github.com/Zhengzefeng1999/WebForge/releases';
  const close = () => {
    if (!applyingRef.current) onClose();
  };
  const retry = () => {
    if (installVersion) onCheckAgain();
    else setAttempt((count) => count + 1);
  };

  return (
    <dialog
      ref={dialogRef}
      aria-labelledby="webforge-update-title"
      onCancel={(event) => { event.preventDefault(); close(); }}
      className="fixed inset-0 m-auto w-[calc(100%-2rem)] max-w-[450px] rounded-xl border p-5 shadow-2xl backdrop:bg-black/55"
      style={{ backgroundColor: 'var(--wf-sidebar)', borderColor: 'var(--wf-border-strong)', color: 'var(--wf-text)' }}
    >
      <h2 id="webforge-update-title" className="text-[16px] font-semibold">WebForge 更新</h2>
      <p className="mt-2 text-[13px]" style={{ color: 'var(--wf-text-dim)' }}>当前版本 v{info?.currentVersion ?? currentVersion}</p>
      <div aria-live="polite" className="my-5 min-h-12 space-y-2 text-[13px]">
        {busy && (
          <div className="flex items-center gap-2" role="status">
            <Loader2 aria-hidden="true" className="h-4 w-4 animate-spin" />
            {status === 'checking' ? '正在检查 GitHub 发布版本…' :
              status === 'downloading' ? `正在下载并校验 v${installVersion}…` : '更新已准备好，正在重启 WebForge…'}
          </div>
        )}
        {status === 'checked' && info && (
          <>
            <p className="font-semibold">{info.available ? `发现新版本 v${info.latestVersion}` : '当前已是最新版本'}</p>
            {info.available && info.canInstall && (
              <p style={{ color: 'var(--wf-text-dim)' }}>
                {info.packageBytes ? `约 ${Math.round(info.packageBytes / 1024 / 1024)} MB · ` : ''}
                升级完成后会重新打开 WebForge。
              </p>
            )}
            {info.available && !info.canInstall && <p>请打开发布页，下载并安装这个版本。</p>}
          </>
        )}
        {error && <p role="alert" style={{ color: 'var(--wf-error)' }}>{error}</p>}
      </div>
      <div className="flex flex-wrap items-center justify-end gap-2 text-[13px]">
        {!busy && (
          <a href={releaseUrl} target="_blank" rel="noreferrer" className="mr-auto rounded px-1 py-1.5 underline"
            style={{ color: 'var(--wf-accent)' }}>
            查看发布页
          </a>
        )}
        {status !== 'restarting' && (
          <button type="button" onClick={close} className="rounded-md px-3 py-1.5 hover:bg-[var(--wf-hover)]">
            {status === 'downloading' ? '取消下载' : '关闭'}
          </button>
        )}
        {status === 'failed' && (
          <button type="button" onClick={retry} className="rounded-md border px-3 py-1.5"
            style={{ borderColor: 'var(--wf-border-strong)' }}>重新检查</button>
        )}
        {status === 'checked' && info?.available && info.canInstall && (
          <button type="button" onClick={() => onInstall(info.latestVersion)}
            className="flex items-center gap-1.5 rounded-md px-3 py-1.5 font-medium hover:opacity-90"
            style={{ backgroundColor: 'var(--wf-accent)', color: 'var(--wf-accent-fg)' }}>
            <ArrowDownToLine aria-hidden="true" className="h-4 w-4" /> 升级并重启
          </button>
        )}
      </div>
    </dialog>
  );
}
