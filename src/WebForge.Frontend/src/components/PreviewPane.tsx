import React, { useCallback, useEffect, useRef, useState } from 'react';
import {
  ChevronDown,
  ChevronUp,
  ExternalLink,
  Minus,
  Monitor,
  Plus,
  RotateCw,
  Search,
  Smartphone,
  Tablet,
  X,
} from 'lucide-react';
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
  zoom: number;
  compactChrome?: boolean; // 纯预览模式下隐藏冗余顶条，改用极简悬浮控件
  fragment?: string;
  findRequest?: { query: string; nonce: number } | null;
  isDraggingSplitter: boolean;
  onViewportChange: (vp: 'desktop' | 'tablet' | 'mobile') => void;
  onZoomChange: (zoom: number) => void;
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
  zoom,
  compactChrome = false,
  fragment,
  findRequest,
  isDraggingSplitter,
  onViewportChange,
  onZoomChange,
  onReload,
  onOpenExternal,
  onOpenVaultFile,
  onOpenVaultExternal,
  onForwardedShortcut,
}) => {
  const iframeRef = useRef<HTMLIFrameElement>(null);
  const stageRef = useRef<HTMLDivElement>(null);
  const findInputRef = useRef<HTMLInputElement>(null);
  const [stageSize, setStageSize] = useState({ width: 0, height: 0 });
  const [findOpen, setFindOpen] = useState(false);
  const [findQuery, setFindQuery] = useState('');
  const [findResult, setFindResult] = useState({ total: 0, current: 0 });
  const findQueryRef = useRef('');
  findQueryRef.current = findQuery;
  const zoomRef = useRef(zoom);
  zoomRef.current = zoom;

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

  const postToFrame = useCallback(
    (msg: Record<string, unknown>) => {
      try {
        iframeRef.current?.contentWindow?.postMessage(msg, previewOrigin);
      } catch {
        // iframe not ready yet
      }
    },
    [previewOrigin]
  );

  // 监听外部触发的页内查找（Ctrl+F 或从全文搜索结果跳转）
  useEffect(() => {
    if (!findRequest) return;
    setFindOpen(true);
    if (findRequest.query) {
      setFindQuery(findRequest.query);
      postToFrame({ type: 'wf-preview:find', query: findRequest.query });
    }
    requestAnimationFrame(() => {
      findInputRef.current?.focus();
      findInputRef.current?.select();
    });
  }, [findRequest, postToFrame]);

  // 切换文件时若非外部查找，收起旧的查找计数
  useEffect(() => {
    setFindResult({ total: 0, current: 0 });
  }, [filePath]);

  // 同步缩放倍率到预览页
  useEffect(() => {
    postToFrame({ type: 'wf-preview:zoom', zoom });
  }, [zoom, postToFrame]);

  // 输入查找词时实时高亮
  useEffect(() => {
    if (!findOpen) return;
    const timer = window.setTimeout(() => {
      postToFrame({ type: 'wf-preview:find', query: findQuery });
    }, 120);
    return () => window.clearTimeout(timer);
  }, [findOpen, findQuery, postToFrame]);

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
      const { type, url, path, combo, fragment: frag, total, current } = e.data as {
        type?: string;
        url?: string;
        path?: string;
        combo?: string;
        fragment?: string;
        total?: number;
        current?: number;
      };
      if (type === 'wf-preview:ready') {
        if (zoomRef.current !== 100) {
          postToFrame({ type: 'wf-preview:zoom', zoom: zoomRef.current });
        }
        if (findQueryRef.current.trim()) {
          postToFrame({ type: 'wf-preview:find', query: findQueryRef.current });
        }
      } else if (type === 'wf-preview:find-result') {
        setFindResult({ total: total ?? 0, current: current ?? 0 });
      } else if (type === 'wf-preview:open-external' && url) {
        postNative({ type: 'open:external-url', url });
      } else if (type === 'wf-preview:open-vault-file' && path) {
        handlersRef.current.onOpenVaultFile(path, frag);
      } else if (type === 'wf-preview:open-vault-external' && path) {
        handlersRef.current.onOpenVaultExternal(path);
      } else if (type === 'wf-preview:shortcut' && combo) {
        if (combo === 'escape' && findQueryRef.current) {
          setFindOpen(false);
          setFindQuery('');
          postToFrame({ type: 'wf-preview:find-clear' });
          return;
        }
        handlersRef.current.onForwardedShortcut(combo);
      }
    };
    window.addEventListener('message', onMsg);
    return () => window.removeEventListener('message', onMsg);
  }, [previewOrigin, postToFrame]);

  const closeFind = () => {
    setFindOpen(false);
    setFindQuery('');
    setFindResult({ total: 0, current: 0 });
    postToFrame({ type: 'wf-preview:find-clear' });
  };

  // 纯预览 + 桌面全宽 + 100% 缩放时隐藏常驻顶部条，让网页阅读空间最大化！
  const showSlimTopBar = !compactChrome || viewport !== 'desktop' || zoom !== 100;

  const renderControls = (isFloating: boolean) => (
    <div className="flex shrink-0 items-center gap-0.5">
      {/* 缩放控制 */}
      <div className="flex items-center gap-0.5">
        <button
          type="button"
          onClick={() => onZoomChange(Math.max(50, zoom - 10))}
          title="缩小页面 (Ctrl+-)"
          aria-label="缩小页面"
          className="flex h-6 w-6 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
        >
          <Minus className="h-3.5 w-3.5" />
        </button>
        <button
          type="button"
          onClick={() => onZoomChange(100)}
          title="点击重置为 100% (Ctrl+0)"
          className="min-w-[40px] rounded-md px-1 py-0.5 text-center font-mono text-[11px] tabular-nums transition-colors hover:bg-[var(--wf-hover)]"
          style={{ color: zoom !== 100 ? 'var(--wf-accent)' : 'var(--wf-text-dim)' }}
        >
          {zoom}%
        </button>
        <button
          type="button"
          onClick={() => onZoomChange(Math.min(200, zoom + 10))}
          title="放大页面 (Ctrl+=)"
          aria-label="放大页面"
          className="flex h-6 w-6 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
        >
          <Plus className="h-3.5 w-3.5" />
        </button>
      </div>

      <span className="mx-1 h-3.5 w-px" style={{ backgroundColor: 'var(--wf-border)' }} />

      {/* 设备视口切换 */}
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
            className="flex h-6 w-6 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
            style={{
              color: active ? 'var(--wf-accent)' : 'var(--wf-text-muted)',
              backgroundColor: active ? 'var(--wf-accent-soft)' : 'transparent',
            }}
          >
            <Icon className="h-3.5 w-3.5" />
          </button>
        );
      })}

      <span className="mx-1 h-3.5 w-px" style={{ backgroundColor: 'var(--wf-border)' }} />

      <button
        type="button"
        onClick={() => {
          setFindOpen(true);
          requestAnimationFrame(() => {
            findInputRef.current?.focus();
            findInputRef.current?.select();
          });
        }}
        title="页内查找 (Ctrl+F)"
        aria-label="页内查找"
        className="flex h-6 w-6 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
        style={{ color: findOpen ? 'var(--wf-accent)' : undefined }}
      >
        <Search className="h-3.5 w-3.5" />
      </button>
      <button
        type="button"
        onClick={onReload}
        title="刷新预览"
        aria-label="刷新预览"
        className="flex h-6 w-6 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
      >
        <RotateCw className="h-3.5 w-3.5" />
      </button>
      {!isFloating && (
        <button
          type="button"
          onClick={onOpenExternal}
          title="在系统浏览器中打开 (Ctrl+Shift+B)"
          aria-label="在系统浏览器中打开"
          className="flex h-6 w-6 items-center justify-center rounded-md transition-colors hover:bg-[var(--wf-hover)]"
        >
          <ExternalLink className="h-3.5 w-3.5" />
        </button>
      )}
    </div>
  );

  return (
    <div className="group/preview relative flex h-full w-full flex-col overflow-hidden" style={{ backgroundColor: 'var(--wf-bg)' }}>
      {/* 仅在分屏、设备视口预览或非 100% 缩放时显示单行轻量工具条 */}
      {showSlimTopBar && (
        <div
          className="flex h-[32px] shrink-0 items-center justify-between gap-2 border-b px-2.5 text-[11px]"
          style={{
            backgroundColor: 'var(--wf-sidebar)',
            borderColor: 'var(--wf-border)',
            color: 'var(--wf-text-dim)',
          }}
        >
          <div className="flex min-w-0 items-center gap-2">
            {logicalWidth > 0 && (
              <span
                className="shrink-0 rounded px-1.5 py-0.5 font-mono tabular-nums"
                style={{ backgroundColor: 'var(--wf-surface)', color: 'var(--wf-text-dim)' }}
                title={displayScale < 1 ? `实际布局宽度 ${logicalWidth}px，显示缩放 ${Math.round(displayScale * 100)}%` : '实际布局宽度'}
              >
                {logicalWidth}px
                {displayScale < 1 && ` · ${Math.round(displayScale * 100)}%`}
              </span>
            )}
            {!compactChrome && (
              <span className="truncate font-mono" style={{ color: 'var(--wf-text-muted)' }} title={filePath}>
                {filePath}
              </span>
            )}
          </div>
          {renderControls(false)}
        </div>
      )}

      {/* 预览画布 */}
      <div
        ref={stageRef}
        className={`relative flex min-h-0 min-w-0 flex-1 justify-center overflow-hidden ${deviceWidth ? 'p-3' : ''}`}
      >
        <div
          className={`relative overflow-hidden bg-white ${deviceWidth ? 'shrink-0 rounded-xl border shadow-lg' : 'h-full w-full'}`}
          style={
            deviceWidth
              ? {
                  width: deviceWidth * displayScale,
                  height: stageSize.height,
                  borderColor: 'var(--wf-border-strong)',
                }
              : undefined
          }
        >
          <iframe
            ref={iframeRef}
            src={frameUrl}
            title={`预览 ${filePath}`}
            className="absolute top-0 left-0 block max-w-none origin-top-left bg-white"
            style={
              deviceWidth
                ? {
                    width: deviceWidth,
                    height: stageSize.height / displayScale,
                    transform: `scale(${displayScale})`,
                  }
                : { width: '100%', height: '100%' }
            }
          />
        </div>

        {/* 沉浸预览模式下的极简悬浮阅读工具胶囊（悬停右上角或聚焦时显现） */}
        {!showSlimTopBar && !findOpen && (
          <div className="pointer-events-none absolute top-2.5 right-3.5 z-20">
            <div
              className="pointer-events-auto wf-popover-shadow flex items-center rounded-xl border px-1.5 py-1 opacity-0 backdrop-blur-md transition-opacity duration-150 group-hover/preview:opacity-95 focus-within:opacity-100 hover:opacity-100"
              style={{
                backgroundColor: 'color-mix(in srgb, var(--wf-surface) 92%, transparent)',
                borderColor: 'var(--wf-border-strong)',
                color: 'var(--wf-text-dim)',
              }}
            >
              {renderControls(true)}
            </div>
          </div>
        )}

        {/* 悬浮页内查找条 (Ctrl+F) */}
        {findOpen && (
          <div
            className="wf-animate-pop wf-popover-shadow absolute top-2.5 right-3.5 z-30 flex items-center gap-1 rounded-xl border px-2.5 py-1.5 backdrop-blur-md"
            style={{
              backgroundColor: 'var(--wf-surface)',
              borderColor: 'var(--wf-border-strong)',
              color: 'var(--wf-text)',
            }}
          >
            <Search className="h-3.5 w-3.5 shrink-0" style={{ color: 'var(--wf-accent)' }} />
            <input
              ref={findInputRef}
              value={findQuery}
              onChange={(e) => setFindQuery(e.target.value)}
              onKeyDown={(e) => {
                if (e.nativeEvent.isComposing) return;
                if (e.key === 'Escape') {
                  e.preventDefault();
                  closeFind();
                } else if (e.key === 'Enter') {
                  e.preventDefault();
                  postToFrame({ type: 'wf-preview:find-step', delta: e.shiftKey ? -1 : 1 });
                }
              }}
              placeholder="在当前网页中查找…"
              aria-label="在当前网页中查找"
              className="w-44 bg-transparent text-[12px] outline-none placeholder:text-[var(--wf-text-muted)]"
              style={{ color: 'var(--wf-text)' }}
            />
            <span
              className="min-w-[44px] text-center font-mono text-[11px] tabular-nums"
              style={{ color: findQuery.trim() && findResult.total === 0 ? 'var(--wf-error)' : 'var(--wf-text-muted)' }}
            >
              {findQuery.trim() ? `${findResult.current}/${findResult.total}` : ''}
            </span>
            <button
              type="button"
              onClick={() => postToFrame({ type: 'wf-preview:find-step', delta: -1 })}
              disabled={findResult.total === 0}
              title="上一个 (Shift+Enter)"
              aria-label="上一个匹配"
              className="flex h-6 w-6 items-center justify-center rounded hover:bg-[var(--wf-hover)] disabled:opacity-35"
            >
              <ChevronUp className="h-3.5 w-3.5" />
            </button>
            <button
              type="button"
              onClick={() => postToFrame({ type: 'wf-preview:find-step', delta: 1 })}
              disabled={findResult.total === 0}
              title="下一个 (Enter)"
              aria-label="下一个匹配"
              className="flex h-6 w-6 items-center justify-center rounded hover:bg-[var(--wf-hover)] disabled:opacity-35"
            >
              <ChevronDown className="h-3.5 w-3.5" />
            </button>
            <button
              type="button"
              onClick={closeFind}
              title="关闭查找 (Esc)"
              aria-label="关闭查找"
              className="flex h-6 w-6 items-center justify-center rounded hover:bg-[var(--wf-hover)]"
              style={{ color: 'var(--wf-text-dim)' }}
            >
              <X className="h-3.5 w-3.5" />
            </button>
          </div>
        )}

        {isDraggingSplitter && <div className="absolute inset-0 z-20 cursor-col-resize" />}
      </div>
    </div>
  );
};
