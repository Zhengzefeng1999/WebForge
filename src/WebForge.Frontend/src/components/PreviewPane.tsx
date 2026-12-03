import React, { useEffect, useRef, useState } from 'react';
import { Monitor, Smartphone, Tablet, RotateCw, ExternalLink } from 'lucide-react';
import { api, postNative } from '../api';

const VIEWPORTS = [
  { id: 'desktop', icon: Monitor, label: '桌面全宽', width: null },
  { id: 'tablet', icon: Tablet, label: '平板', width: 768 },
  { id: 'mobile', icon: Smartphone, label: '手机', width: 390 },
] as const;

interface PreviewPaneProps {
  filePath: string;
  revision: number;
  viewport: 'desktop' | 'tablet' | 'mobile';
  fragment?: string;
  isDraggingSplitter: boolean;
  onViewportChange: (vp: 'desktop' | 'tablet' | 'mobile') => void;
  onReload: () => void;
  onOpenExternal: () => void;
  onOpenVaultFile: (relativePath: string, fragment?: string) => void;
  onOpenVaultExternal: (relativePath: string) => void;
  onForwardedShortcut: (combo: string) => void;
}

export const PreviewPane: React.FC<PreviewPaneProps> = ({
  filePath,
  revision,
  viewport,
  fragment,
  isDraggingSplitter,
  onViewportChange,
  onReload,
  onOpenExternal,
  onOpenVaultFile,
  onOpenVaultExternal,
  onForwardedShortcut,
}) => {
  const iframeRef = useRef<HTMLIFrameElement>(null);
  const stageRef = useRef<HTMLDivElement>(null);
  const [stageSize, setStageSize] = useState({ width: 0, height: 0 });
  const handlersRef = useRef({ onOpenVaultFile, onOpenVaultExternal, onForwardedShortcut });
  handlersRef.current = { onOpenVaultFile, onOpenVaultExternal, onForwardedShortcut };

  const previewUrl = api.buildPreviewUrl(filePath, revision);
  const previewOrigin = new URL(previewUrl, window.location.href).origin;
  const frameUrl = fragment?.startsWith('#') ? previewUrl + fragment : previewUrl;
  const deviceWidth = VIEWPORTS.find((item) => item.id === viewport)?.width ?? null;
  const displayScale = deviceWidth && stageSize.width > 0
    ? Math.min(1, stageSize.width / deviceWidth)
    : 1;
  const logicalWidth = deviceWidth ?? Math.round(stageSize.width);

  useEffect(() => {
    const stage = stageRef.current;
    if (!stage) return;
    const observer = new ResizeObserver(([entry]) => {
      const { width, height } = entry.contentRect;
      setStageSize({ width, height });
    });
    observer.observe(stage);
    return () => observer.disconnect();
  }, []);

  useEffect(() => {
    const onMsg = (e: MessageEvent) => {
      if (e.source !== iframeRef.current?.contentWindow || e.origin !== previewOrigin) return;
      if (!e.data || typeof e.data !== 'object') return;
      const { type, url, path, combo, fragment } = e.data as {
        type?: string;
        url?: string;
        path?: string;
        combo?: string;
        fragment?: string;
      };
      if (type === 'wf-preview:open-external' && url) {
        postNative({ type: 'open:external-url', url });
      } else if (type === 'wf-preview:open-vault-file' && path) {
        handlersRef.current.onOpenVaultFile(path, fragment);
      } else if (type === 'wf-preview:open-vault-external' && path) {
        handlersRef.current.onOpenVaultExternal(path);
      } else if (type === 'wf-preview:shortcut' && combo) {
        handlersRef.current.onForwardedShortcut(combo);
      }
    };
    window.addEventListener('message', onMsg);
    return () => window.removeEventListener('message', onMsg);
  }, [previewOrigin]);

  return (
    <div className="relative flex h-full w-full flex-col overflow-hidden" style={{ backgroundColor: 'var(--wf-bg)' }}>
      <div
        className="flex min-h-9 shrink-0 flex-wrap items-center justify-between gap-x-3 gap-y-1 border-b px-2.5 py-1 text-[12px]"
        style={{
          backgroundColor: 'var(--wf-sidebar)',
          borderColor: 'var(--wf-border)',
          color: 'var(--wf-text-dim)',
        }}
      >
        <div className="flex min-w-0 flex-1 items-center gap-2">
          {logicalWidth > 0 && (
            <span
              className="shrink-0 rounded px-1.5 py-0.5 font-mono tabular-nums"
              style={{ backgroundColor: 'var(--wf-surface)' }}
              title={displayScale < 1 ? `实际布局宽度 ${logicalWidth}px，显示缩放 ${Math.round(displayScale * 100)}%` : '实际布局宽度'}
            >
              {logicalWidth}px
              {displayScale < 1 && ` · ${Math.round(displayScale * 100)}%`}
            </span>
          )}
          <span className="truncate" title={filePath}>{filePath}</span>
        </div>

        <div className="flex shrink-0 items-center gap-0.5">
          {VIEWPORTS.map((item) => {
            const Icon = item.icon;
            const active = viewport === item.id;
            const label = item.width ? `${item.label} ${item.width}px` : item.label;
            return (
              <button
                key={item.id}
                type="button"
                onClick={() => onViewportChange(item.id)}
                title={label}
                aria-label={label}
                aria-pressed={active}
                className="flex h-7 w-7 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
                style={{
                  color: active ? 'var(--wf-accent)' : 'var(--wf-text-muted)',
                  backgroundColor: active ? 'var(--wf-accent-soft)' : 'transparent',
                }}
              >
                <Icon className="h-4 w-4" />
              </button>
            );
          })}

          <span className="mx-1 h-4 w-px" style={{ backgroundColor: 'var(--wf-border)' }} />
          <button
            type="button"
            onClick={onReload}
            title="刷新预览"
            aria-label="刷新预览"
            className="flex h-7 w-7 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
          >
            <RotateCw className="h-4 w-4" />
          </button>
          <button
            type="button"
            onClick={onOpenExternal}
            title="在系统浏览器中打开 (Ctrl+Shift+B)"
            aria-label="在系统浏览器中打开"
            className="flex h-7 w-7 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
          >
            <ExternalLink className="h-4 w-4" />
          </button>
        </div>
      </div>

      <div
        ref={stageRef}
        className={`relative flex min-h-0 min-w-0 flex-1 justify-center overflow-hidden ${deviceWidth ? 'p-3' : ''}`}
      >
        <div
          className={`relative overflow-hidden bg-white ${deviceWidth ? 'shrink-0 rounded-xl shadow-lg' : 'h-full w-full'}`}
          style={deviceWidth ? { width: deviceWidth * displayScale, height: stageSize.height } : undefined}
        >
          <iframe
            ref={iframeRef}
            src={frameUrl}
            title={`预览 ${filePath}`}
            className="absolute top-0 left-0 block max-w-none origin-top-left bg-white"
            style={deviceWidth ? {
              width: deviceWidth,
              height: stageSize.height / displayScale,
              transform: `scale(${displayScale})`,
            } : { width: '100%', height: '100%' }}
          />
        </div>
        {isDraggingSplitter && <div className="absolute inset-0 z-20 cursor-col-resize" />}
      </div>
    </div>
  );
};