import React, { useEffect, useRef } from 'react';
import { Monitor, Smartphone, Tablet, RotateCw, ExternalLink } from 'lucide-react';
import { api, postNative } from '../api';

interface PreviewPaneProps {
  filePath: string;
  revision: number;
  viewport: 'desktop' | 'tablet' | 'mobile';
  isDraggingSplitter: boolean;
  onViewportChange: (vp: 'desktop' | 'tablet' | 'mobile') => void;
  onReload: () => void;
  onOpenExternal: () => void;
  onOpenVaultFile: (relativePath: string) => void;
  onOpenVaultExternal: (relativePath: string) => void;
  onForwardedShortcut: (combo: string) => void;
}

export const PreviewPane: React.FC<PreviewPaneProps> = ({
  filePath,
  revision,
  viewport,
  isDraggingSplitter,
  onViewportChange,
  onReload,
  onOpenExternal,
  onOpenVaultFile,
  onOpenVaultExternal,
  onForwardedShortcut,
}) => {
  const iframeRef = useRef<HTMLIFrameElement>(null);

  const handlersRef = useRef({
    onOpenVaultFile,
    onOpenVaultExternal,
    onForwardedShortcut,
  });
  handlersRef.current = { onOpenVaultFile, onOpenVaultExternal, onForwardedShortcut };

  // 监听来自隔离预览 Origin 的桥接消息（外链打开、Vault 内页面互跳、快捷键转发）
  useEffect(() => {
    const onMsg = (e: MessageEvent) => {
      if (!e.data || typeof e.data !== 'object') return;
      const { type, url, path, combo } = e.data as {
        type?: string;
        url?: string;
        path?: string;
        combo?: string;
      };
      if (type === 'wf-preview:open-external' && url) {
        postNative({ type: 'open:external-url', url });
      } else if (type === 'wf-preview:open-vault-file' && path) {
        handlersRef.current.onOpenVaultFile(path);
      } else if (type === 'wf-preview:open-vault-external' && path) {
        handlersRef.current.onOpenVaultExternal(path);
      } else if (type === 'wf-preview:shortcut' && combo) {
        handlersRef.current.onForwardedShortcut(combo);
      }
    };
    window.addEventListener('message', onMsg);
    return () => window.removeEventListener('message', onMsg);
  }, []);

  const previewUrl = api.buildPreviewUrl(filePath, revision);

  const widthClass =
    viewport === 'mobile'
      ? 'w-[390px] max-w-full rounded-xl shadow-2xl border my-3'
      : viewport === 'tablet'
      ? 'w-[768px] max-w-full rounded-xl shadow-2xl border my-3'
      : 'w-full h-full';

  return (
    <div
      className="relative flex h-full w-full flex-col overflow-hidden"
      style={{ backgroundColor: viewport === 'desktop' ? '#ffffff' : 'var(--wf-bg)' }}
    >
      {/* 极简浮动预览工具条（悬停或非桌面视口时清晰可见） */}
      <div
        className="flex h-[30px] shrink-0 items-center justify-between border-b px-2.5 text-[11px]"
        style={{
          backgroundColor: 'var(--wf-sidebar)',
          borderColor: 'var(--wf-border)',
          color: 'var(--wf-text-dim)',
        }}
      >
        <div className="flex items-center gap-1 truncate">
          <span className="h-1.5 w-1.5 rounded-full" style={{ backgroundColor: 'var(--wf-success)' }} />
          <span className="truncate font-mono text-[10.5px]" style={{ color: 'var(--wf-text-muted)' }}>
            /{filePath}
          </span>
        </div>

        <div className="flex shrink-0 items-center gap-0.5">
          {(
            [
              { id: 'desktop', icon: Monitor, label: '桌面全宽' },
              { id: 'tablet', icon: Tablet, label: '平板 768px' },
              { id: 'mobile', icon: Smartphone, label: '手机 390px' },
            ] as const
          ).map((item) => {
            const Icon = item.icon;
            const active = viewport === item.id;
            return (
              <button
                key={item.id}
                type="button"
                onClick={() => onViewportChange(item.id)}
                title={item.label}
                className="flex h-5 w-6 items-center justify-center rounded transition-colors hover:bg-[var(--wf-hover)]"
                style={{
                  color: active ? 'var(--wf-accent)' : 'var(--wf-text-muted)',
                  backgroundColor: active ? 'var(--wf-accent-soft)' : 'transparent',
                }}
              >
                <Icon className="h-3.5 w-3.5" />
              </button>
            );
          })}

          <div className="mx-1 h-3 w-[1px]" style={{ backgroundColor: 'var(--wf-border)' }} />

          <button
            type="button"
            onClick={onReload}
            title="刷新预览"
            className="flex h-5 w-6 items-center justify-center rounded transition-colors hover:bg-[var(--wf-hover)]"
            style={{ color: 'var(--wf-text-dim)' }}
          >
            <RotateCw className="h-3 w-3" />
          </button>
          <button
            type="button"
            onClick={onOpenExternal}
            title="在系统浏览器中打开 (Ctrl+Shift+B)"
            className="flex h-5 w-6 items-center justify-center rounded transition-colors hover:bg-[var(--wf-hover)]"
            style={{ color: 'var(--wf-text-dim)' }}
          >
            <ExternalLink className="h-3 w-3" />
          </button>
        </div>
      </div>

      {/* 预览渲染容器 */}
      <div className="relative flex flex-1 justify-center overflow-auto">
        <iframe
          ref={iframeRef}
          src={previewUrl}
          title={filePath}
          className={`bg-white transition-[width] duration-200 ${widthClass}`}
          style={{
            borderColor: 'var(--wf-border-strong)',
            height: viewport === 'desktop' ? '100%' : 'calc(100% - 24px)',
          }}
        />
        {/* 拖动分屏分割线时覆盖透明层，避免 iframe 抢走指针导致卡顿 */}
        {isDraggingSplitter && <div className="absolute inset-0 z-20 cursor-col-resize bg-transparent" />}
      </div>
    </div>
  );
};
