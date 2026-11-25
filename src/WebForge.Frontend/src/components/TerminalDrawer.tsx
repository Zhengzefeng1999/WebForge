import React, { useEffect, useRef, useState } from 'react';
import { Terminal as XTerm } from '@xterm/xterm';
import { FitAddon } from '@xterm/addon-fit';
import { WebLinksAddon } from '@xterm/addon-web-links';
import { ExternalLink, RotateCw, Trash2, X, TerminalSquare } from 'lucide-react';
import type { ThemeDefinition } from '../themes';
import { api, postNative } from '../api';

interface TerminalDrawerProps {
  visible: boolean;
  height: number;
  shell: 'powershell' | 'cmd';
  theme: ThemeDefinition;
  vaultPath: string;
  onChangeShell: (shell: 'powershell' | 'cmd') => void;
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
  const fitRef = useRef<FitAddon | null>(null);
  const wsRef = useRef<WebSocket | null>(null);
  const [sessionKey, setSessionKey] = useState(0);
  const [status, setStatus] = useState<'connecting' | 'connected' | 'closed'>('closed');

  // 初始化 xterm.js + 连接 Windows ConPTY WebSocket
  useEffect(() => {
    if (!visible || !containerRef.current) return;

    const term = new XTerm({
      cursorBlink: true,
      cursorStyle: 'bar',
      fontSize: 13,
      lineHeight: 1.32,
      fontFamily: "'Cascadia Code', 'JetBrains Mono', 'Consolas', monospace",
      theme: theme.xterm,
      scrollback: 5000,
      allowProposedApi: true,
    });

    const fit = new FitAddon();
    const links = new WebLinksAddon((_ev, uri) => {
      postNative({ type: 'open:external-url', url: uri });
    });

    term.loadAddon(fit);
    term.loadAddon(links);
    term.open(containerRef.current);

    termRef.current = term;
    fitRef.current = fit;

    const doFit = () => {
      try {
        fit.fit();
        if (wsRef.current?.readyState === WebSocket.OPEN) {
          wsRef.current.send(
            JSON.stringify({ type: 'resize', cols: term.cols, rows: term.rows })
          );
        }
      } catch {
        // ignore layout race
      }
    };

    requestAnimationFrame(() => {
      doFit();
      term.focus();
    });

    setStatus('connecting');
    const ws = new WebSocket(api.buildTerminalWsUrl(shell, term.cols || 100, term.rows || 24));
    wsRef.current = ws;

    ws.onopen = () => {
      setStatus('connected');
      doFit();
    };

    ws.onmessage = (ev) => {
      try {
        const msg = JSON.parse(ev.data as string) as { type?: string; data?: string; code?: number };
        if (msg.type === 'output' && msg.data) {
          term.write(msg.data);
        } else if (msg.type === 'exit') {
          term.writeln(`\r\n\x1b[33m[终端进程已退出，代码 ${msg.code ?? 0}，点击右上角重连]\x1b[0m`);
          setStatus('closed');
        }
      } catch {
        // ignore
      }
    };

    ws.onclose = () => setStatus('closed');
    ws.onerror = () => setStatus('closed');

    const dataDisp = term.onData((data) => {
      if (ws.readyState === WebSocket.OPEN) {
        ws.send(JSON.stringify({ type: 'input', data }));
      }
    });

    const ro = new ResizeObserver(() => doFit());
    ro.observe(containerRef.current);

    return () => {
      ro.disconnect();
      dataDisp.dispose();
      try {
        ws.close();
      } catch {
        // ignore
      }
      wsRef.current = null;
      term.dispose();
      termRef.current = null;
      fitRef.current = null;
    };
  }, [visible, shell, vaultPath, sessionKey]);

  // 实时同步主题色板，无需重启终端进程
  useEffect(() => {
    if (termRef.current) {
      termRef.current.options.theme = theme.xterm;
    }
  }, [theme]);

  // 高度拖拽调整
  const startDrag = (e: React.MouseEvent) => {
    e.preventDefault();
    const startY = e.clientY;
    const startH = height;
    const onMove = (ev: MouseEvent) => {
      const next = Math.max(150, Math.min(560, startH + (startY - ev.clientY)));
      onResizeHeight(next);
    };
    const onUp = () => {
      window.removeEventListener('mousemove', onMove);
      window.removeEventListener('mouseup', onUp);
    };
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp);
  };

  if (!visible) return null;

  return (
    <div
      className="flex shrink-0 flex-col border-t"
      style={{
        height,
        backgroundColor: 'var(--wf-bg)',
        borderColor: 'var(--wf-border-strong)',
      }}
    >
      {/* 顶部拖拽条 */}
      <div
        onMouseDown={startDrag}
        className="h-[4px] w-full cursor-row-resize transition-colors hover:bg-[var(--wf-accent)]"
      />

      {/* 终端标题栏 */}
      <div
        className="flex h-[32px] shrink-0 items-center justify-between border-b px-3"
        style={{
          backgroundColor: 'var(--wf-sidebar)',
          borderColor: 'var(--wf-border)',
        }}
      >
        <div className="flex items-center gap-2">
          <TerminalSquare className="h-3.5 w-3.5" style={{ color: 'var(--wf-accent)' }} />
          <span className="text-[11.5px] font-semibold" style={{ color: 'var(--wf-text)' }}>
            集成终端 (ConPTY)
          </span>
          <span
            className="h-1.5 w-1.5 rounded-full"
            style={{
              backgroundColor:
                status === 'connected'
                  ? 'var(--wf-success)'
                  : status === 'connecting'
                  ? 'var(--wf-warning)'
                  : 'var(--wf-error)',
            }}
          />
          <div
            className="ml-1 flex items-center rounded-md p-0.5 text-[10.5px]"
            style={{ backgroundColor: 'var(--wf-surface)' }}
          >
            {(['powershell', 'cmd'] as const).map((sh) => (
              <button
                key={sh}
                type="button"
                onClick={() => onChangeShell(sh)}
                className="rounded px-2 py-0.5 font-mono transition-colors"
                style={{
                  backgroundColor: shell === sh ? 'var(--wf-accent-soft)' : 'transparent',
                  color: shell === sh ? 'var(--wf-accent)' : 'var(--wf-text-muted)',
                }}
              >
                {sh === 'powershell' ? 'PowerShell' : 'CMD'}
              </button>
            ))}
          </div>
        </div>

        <div className="flex items-center gap-1">
          <button
            type="button"
            onClick={() => api.openExternalTerminal(shell)}
            title="在系统外部终端窗口中打开"
            className="flex h-6 items-center gap-1 rounded px-1.5 text-[11px] transition-colors hover:bg-[var(--wf-hover)]"
            style={{ color: 'var(--wf-text-dim)' }}
          >
            <ExternalLink className="h-3 w-3" />
            <span>外部窗口</span>
          </button>
          <button
            type="button"
            onClick={() => termRef.current?.clear()}
            title="清屏"
            className="flex h-6 w-6 items-center justify-center rounded transition-colors hover:bg-[var(--wf-hover)]"
            style={{ color: 'var(--wf-text-dim)' }}
          >
            <Trash2 className="h-3.5 w-3.5" />
          </button>
          <button
            type="button"
            onClick={() => setSessionKey((k) => k + 1)}
            title="重启终端会话"
            className="flex h-6 w-6 items-center justify-center rounded transition-colors hover:bg-[var(--wf-hover)]"
            style={{ color: 'var(--wf-text-dim)' }}
          >
            <RotateCw className="h-3.5 w-3.5" />
          </button>
          <button
            type="button"
            onClick={onClose}
            title="收起终端 (Ctrl+`)"
            className="flex h-6 w-6 items-center justify-center rounded transition-colors hover:bg-[var(--wf-hover)]"
            style={{ color: 'var(--wf-text-dim)' }}
          >
            <X className="h-3.5 w-3.5" />
          </button>
        </div>
      </div>

      {/* xterm 画布 */}
      <div ref={containerRef} className="min-h-0 flex-1 overflow-hidden" />
    </div>
  );
};
