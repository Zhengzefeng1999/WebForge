import React, { useEffect, useRef, useState } from 'react';
import '@xterm/xterm/css/xterm.css';
import { Terminal as XTerm } from '@xterm/xterm';
import { FitAddon } from '@xterm/addon-fit';
import { WebLinksAddon } from '@xterm/addon-web-links';
import { ExternalLink, RotateCw, Square, Trash2, X, TerminalSquare } from 'lucide-react';
import type { ThemeDefinition } from '../themes';
import { api, postNative } from '../api';
import { ConfirmModal } from './Overlays';

type Shell = 'powershell' | 'cmd';

interface TerminalLaunch {
  shell: Shell;
  vaultPath: string;
}

interface TerminalStatus {
  phase: 'idle' | 'starting' | 'ready' | 'closed' | 'error';
  message: string;
  cwd?: string;
}

type TerminalAction = { type: 'stop' } | { type: 'restart'; shell: Shell };

interface TerminalDrawerProps {
  visible: boolean;
  height: number;
  shell: Shell;
  theme: ThemeDefinition;
  vaultPath: string;
  onChangeShell: (shell: Shell) => void;
  onResizeHeight: (height: number) => void;
  onClose: () => void;
}

export const TerminalDrawer: React.FC<TerminalDrawerProps> = ({
  visible,
  height,
  shell,
  theme,
  vaultPath,
  onChangeShell,
  onResizeHeight,
  onClose,
}) => {
  const containerRef = useRef<HTMLDivElement>(null);
  const termRef = useRef<XTerm | null>(null);
  const focusAndFitRef = useRef<(() => void) | null>(null);
  const disconnectRef = useRef<(() => void) | null>(null);
  const visibleRef = useRef(visible);
  const themeRef = useRef(theme);
  visibleRef.current = visible;
  themeRef.current = theme;

  const [launch, setLaunch] = useState<TerminalLaunch | null>(null);
  const [status, setStatus] = useState<TerminalStatus>({ phase: 'idle', message: '等待启动' });
  const [pendingAction, setPendingAction] = useState<TerminalAction | null>(null);
  const [openingExternal, setOpeningExternal] = useState(false);
  const [externalError, setExternalError] = useState('');
  const [dragHeight, setDragHeight] = useState<number | null>(null);
  const effectiveHeight = dragHeight ?? height;

  const selectedShell = launch?.shell ?? shell;
  const isLive = status.phase === 'starting' || status.phase === 'ready';
  const differentVault = Boolean(launch && launch.vaultPath !== vaultPath);

  // 首次展开时启动会话。之后折叠面板只影响显示。
  useEffect(() => {
    if (visible && !launch) setLaunch({ shell, vaultPath });
  }, [visible, launch, shell, vaultPath]);

  useEffect(() => {
    const container = containerRef.current;
    if (!launch || !container) return;

    const term = new XTerm({
      cursorBlink: true,
      cursorStyle: 'bar',
      fontSize: 13,
      lineHeight: 1.32,
      fontFamily: "'Cascadia Code', 'JetBrains Mono', 'Consolas', monospace",
      theme: themeRef.current.xterm,
      scrollback: 5000,
      allowProposedApi: true,
    });

    const fit = new FitAddon();
    const links = new WebLinksAddon((_ev, uri) => {
      postNative({ type: 'open:external-url', url: uri });
    });

    term.loadAddon(fit);
    term.loadAddon(links);
    term.open(container);

    termRef.current = term;
    let ws: WebSocket | undefined;
    let ready = false;

    const doFit = () => {
      if (!visibleRef.current) return;
      fit.fit();
      if (ready && ws?.readyState === WebSocket.OPEN) {
        ws.send(JSON.stringify({ type: 'resize', cols: term.cols, rows: term.rows }));
      }
    };
    const focusAndFit = () => {
      doFit();
      if (visibleRef.current) term.focus();
    };
    focusAndFitRef.current = focusAndFit;
    const frame = requestAnimationFrame(focusAndFit);

    const disconnect = () => {
      if (!ws) return;
      ws.onmessage = null;
      ws.onclose = null;
      ws.onerror = null;
      if (ws.readyState < WebSocket.CLOSING) ws.close();
      ws = undefined;
      ready = false;
    };
    disconnectRef.current = disconnect;

    setStatus({ phase: 'starting', message: '正在启动终端…' });
    try {
      ws = new WebSocket(api.buildTerminalWsUrl(launch.shell, term.cols, term.rows));
      ws.onmessage = (ev) => {
        let msg: { type?: string; data?: string; code?: number; cwd?: string };
        try {
          msg = JSON.parse(ev.data as string);
        } catch {
          return;
        }
        if (msg.type === 'output' && msg.data) {
          term.write(msg.data);
        } else if (msg.type === 'ready') {
          ready = true;
          setStatus({ phase: 'ready', message: '终端运行中', cwd: msg.cwd });
          doFit();
        } else if (msg.type === 'exit') {
          const message = `终端进程已退出（代码 ${msg.code ?? 0}）`;
          term.writeln(`\r\n\x1b[33m[${message}]\x1b[0m`);
          setStatus((current) => ({ ...current, phase: 'closed', message }));
          disconnect();
        }
      };
      ws.onclose = () => {
        const message = ready ? '终端连接已断开' : '终端启动失败，请查看输出';
        ready = false;
        setStatus((current) => current.phase === 'error' ? current : { ...current, phase: 'error', message });
      };
      ws.onerror = () => {
        ready = false;
        setStatus((current) => ({ ...current, phase: 'error', message: '终端连接失败，请查看输出或重新启动' }));
        disconnect();
      };
    } catch (error) {
      setStatus({ phase: 'error', message: `终端启动失败：${(error as Error).message}` });
    }

    const dataDisp = term.onData((data) => {
      if (ready && ws?.readyState === WebSocket.OPEN) {
        ws.send(JSON.stringify({ type: 'input', data }));
      }
    });
    const observer = new ResizeObserver(doFit);
    observer.observe(container);

    return () => {
      cancelAnimationFrame(frame);
      observer.disconnect();
      dataDisp.dispose();
      disconnect();
      disconnectRef.current = null;
      focusAndFitRef.current = null;
      term.dispose();
      termRef.current = null;
    };
  }, [launch]);

  useEffect(() => {
    if (!visible) return;
    const frame = requestAnimationFrame(() => focusAndFitRef.current?.());
    return () => cancelAnimationFrame(frame);
  }, [visible]);

  useEffect(() => {
    if (termRef.current) {
      termRef.current.options.theme = theme.xterm;
    }
  }, [theme]);

  const runAction = (action: TerminalAction) => {
    if (action.type === 'stop') {
      disconnectRef.current?.();
      setStatus((current) => ({ ...current, phase: 'closed', message: '终端已停止' }));
      return;
    }

    if (action.shell !== shell) onChangeShell(action.shell);
    setLaunch({ shell: action.shell, vaultPath });
  };

  const requestAction = (action: TerminalAction) => {
    if (isLive) setPendingAction(action);
    else runAction(action);
  };

  const openExternal = async () => {
    setOpeningExternal(true);
    setExternalError('');
    try {
      await api.openExternalTerminal(selectedShell);
    } catch (error) {
      setExternalError(`无法打开系统终端：${(error as Error).message}`);
    } finally {
      setOpeningExternal(false);
    }
  };

  // 高度拖拽调整（拖拽期间仅更新本地态，松手时持久化，彻底避免每帧写配置掉帧）
  const startDrag = (e: React.MouseEvent) => {
    e.preventDefault();
    const startY = e.clientY;
    const startH = effectiveHeight;
    let latestH = startH;
    const onMove = (ev: MouseEvent) => {
      latestH = Math.max(150, Math.min(560, startH + (startY - ev.clientY)));
      setDragHeight(latestH);
    };
    const onUp = () => {
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
      setDragHeight(null);
      if (latestH !== height) onResizeHeight(latestH);
    };
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
  };

  return (
    <div
      data-terminal-panel
      className="flex shrink-0 flex-col border-t"
      style={{
        display: visible ? undefined : 'none',
        height: effectiveHeight,
        backgroundColor: 'var(--wf-bg)',
        borderColor: 'var(--wf-border-strong)',
      }}
    >
      {/* 顶部拖拽条 */}
      <div
        onMouseDown={startDrag}
        className="h-[4px] w-full cursor-row-resize transition-colors hover:bg-[var(--wf-accent)]"
      />

      {/* 单层紧凑终端标题栏（合并状态与工作目录，节省 24px 垂直空间） */}
      <div
        className="flex h-[32px] shrink-0 items-center justify-between gap-2 border-b px-3"
        style={{
          backgroundColor: 'var(--wf-sidebar)',
          borderColor: 'var(--wf-border)',
        }}
      >
        <div className="flex min-w-0 items-center gap-2">
          <TerminalSquare className="h-3.5 w-3.5 shrink-0" style={{ color: 'var(--wf-accent)' }} />
          <span className="shrink-0 text-[12px] font-semibold" style={{ color: 'var(--wf-text)' }}>
            终端
          </span>
          <span
            className="h-1.5 w-1.5 shrink-0 rounded-full"
            title={status.message}
            style={{
              backgroundColor:
                status.phase === 'ready'
                  ? 'var(--wf-success)'
                  : status.phase === 'starting'
                  ? 'var(--wf-warning)'
                  : status.phase === 'error'
                  ? 'var(--wf-error)'
                  : 'var(--wf-text-muted)',
            }}
          />
          <div
            className="ml-0.5 flex shrink-0 items-center rounded-md p-0.5 text-[11px]"
            style={{ backgroundColor: 'var(--wf-surface)' }}
          >
            {(['powershell', 'cmd'] as const).map((sh) => (
              <button
                key={sh}
                type="button"
                aria-pressed={selectedShell === sh}
                onClick={() => {
                  if (selectedShell !== sh) requestAction({ type: 'restart', shell: sh });
                }}
                className="rounded px-2 py-0.5 font-mono transition-colors"
                style={{
                  backgroundColor: selectedShell === sh ? 'var(--wf-accent-soft)' : 'transparent',
                  color: selectedShell === sh ? 'var(--wf-accent)' : 'var(--wf-text-muted)',
                }}
              >
                {sh === 'powershell' ? 'PowerShell' : 'CMD'}
              </button>
            ))}
          </div>
          {status.cwd && (
            <span className="truncate font-mono text-[11px]" style={{ color: 'var(--wf-text-muted)' }} title={status.cwd}>
              {status.cwd}
            </span>
          )}
        </div>

        <div className="flex shrink-0 items-center gap-1">
          <button
            type="button"
            onClick={() => void openExternal()}
            disabled={openingExternal}
            title="在当前 Vault 目录新开独立的系统终端"
            className="flex h-6 items-center gap-1 rounded px-1.5 text-[11px] transition-colors hover:bg-[var(--wf-hover)]"
            style={{ color: 'var(--wf-text-dim)' }}
          >
            <ExternalLink className="h-3 w-3" />
            <span>{openingExternal ? '打开中…' : '系统终端'}</span>
          </button>
          <button
            type="button"
            onClick={() => termRef.current?.clear()}
            title="清屏"
            aria-label="清屏"
            className="flex h-6 w-6 items-center justify-center rounded transition-colors hover:bg-[var(--wf-hover)]"
            style={{ color: 'var(--wf-text-dim)' }}
          >
            <Trash2 className="h-3.5 w-3.5" />
          </button>
          <button
            type="button"
            onClick={() => requestAction({ type: 'stop' })}
            disabled={!isLive}
            title="停止终端会话"
            aria-label="停止终端会话"
            className="flex h-6 w-6 items-center justify-center rounded transition-colors hover:bg-[var(--wf-hover)] disabled:opacity-40"
            style={{ color: 'var(--wf-text-dim)' }}
          >
            <Square className="h-3 w-3" />
          </button>
          <button
            type="button"
            onClick={() => requestAction({ type: 'restart', shell: selectedShell })}
            title={isLive ? '重启终端会话' : '启动新终端会话'}
            aria-label={isLive ? '重启终端会话' : '启动新终端会话'}
            className="flex h-6 w-6 items-center justify-center rounded transition-colors hover:bg-[var(--wf-hover)]"
            style={{ color: 'var(--wf-text-dim)' }}
          >
            <RotateCw className="h-3.5 w-3.5" />
          </button>
          <button
            type="button"
            onClick={onClose}
            title="收起终端 (Ctrl+`)"
            aria-label="收起终端"
            className="flex h-6 w-6 items-center justify-center rounded transition-colors hover:bg-[var(--wf-hover)]"
            style={{ color: 'var(--wf-text-dim)' }}
          >
            <X className="h-3.5 w-3.5" />
          </button>
        </div>
      </div>

      {/* 仅在异常、已退出或切换 Vault 后目录不一致时才显示轻提示条 */}
      {(status.phase === 'error' || status.phase === 'closed' || (differentVault && isLive) || externalError) && (
        <div
          className="flex min-h-6 shrink-0 items-center justify-between gap-2 border-b px-3 py-0.5 text-[11px]"
          style={{ borderColor: 'var(--wf-border)', color: 'var(--wf-text-dim)' }}
        >
          <span role="status" style={{ color: status.phase === 'error' || externalError ? 'var(--wf-error)' : 'var(--wf-warning)' }}>
            {externalError || (differentVault && isLive ? '当前终端仍在原收藏库目录，可点击重启切换至新目录' : status.message)}
          </span>
        </div>
      )}

      {/* xterm 画布 */}
      <div ref={containerRef} className="min-h-0 flex-1 overflow-hidden" />
      <ConfirmModal
        state={pendingAction ? {
          title: pendingAction.type === 'stop' ? '停止当前终端？' : '结束当前会话并新开终端？',
          message: '当前终端进程和其中运行的命令会结束。',
          danger: true,
          primaryLabel: pendingAction.type === 'stop' ? '停止终端' : '新开终端',
          onPrimary: () => runAction(pendingAction),
        } : null}
        onClose={() => setPendingAction(null)}
      />
    </div>
  );
};
