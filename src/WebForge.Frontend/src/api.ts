import type {
  AppSettings,
  BootConfig,
  BootstrapResponse,
  GitCommitDetail,
  GitLogEntry,
  GitOverview,
  HtmlDocumentMeta,
  SearchResult,
  VaultSnapshot,
} from './types';

declare global {
  interface Window {
    __WEBFORGE_BOOT__?: BootConfig;
    chrome?: {
      webview?: {
        postMessage: (msg: unknown) => void;
        postMessageWithAdditionalObjects?: (msg: unknown, objects: unknown[]) => void;
      };
    };
  }
}

export function getBootConfig(): BootConfig {
  if (window.__WEBFORGE_BOOT__) return window.__WEBFORGE_BOOT__;
  // 开发期独立在浏览器中打开 Vite 时，允许通过 URL query 传入后端地址与 token 进行联调
  const params = new URLSearchParams(window.location.search);
  return {
    apiBaseUrl: params.get('api') || 'http://127.0.0.1:18522',
    internalToken: params.get('token') || '',
    previewBaseUrl: params.get('preview') || 'http://127.0.0.1:18622',
    apiPort: Number(params.get('port') || 18522),
    version: '3.0.0',
    maximized: false,
  };
}

export function postNative(msg: Record<string, unknown>) {
  try {
    window.chrome?.webview?.postMessage(msg);
  } catch {
    // 浏览器预览模式下静默忽略
  }
}

export function postNativeDropFiles(files: File[], targetFolder: string) {
  try {
    window.chrome?.webview?.postMessageWithAdditionalObjects?.(
      { type: 'files:drop', targetFolder },
      files
    );
  } catch {
    // non-WebView2 fallback
  }
}

export function isWebViewHost(): boolean {
  return Boolean(window.chrome?.webview);
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const boot = getBootConfig();
  const headers: Record<string, string> = {
    'X-WebForge-Internal-Token': boot.internalToken,
    ...(init?.headers as Record<string, string> | undefined),
  };
  if (init?.body && !headers['Content-Type']) {
    headers['Content-Type'] = 'application/json';
  }

  const res = await fetch(`${boot.apiBaseUrl}${path}`, {
    ...init,
    headers,
  });

  const data = await res.json().catch(() => ({}));
  if (!res.ok) {
    throw new Error(data.error || data.message || `请求失败 (${res.status})`);
  }
  return data as T;
}

export const api = {
  bootstrap: () => request<BootstrapResponse>('/internal/bootstrap'),

  pickVault: () =>
    request<{ cancelled: boolean; vault?: VaultSnapshot; git?: GitOverview | null; settings?: AppSettings }>(
      '/internal/vault/pick',
      { method: 'POST' }
    ),

  openVault: (path: string) =>
    request<{ vault: VaultSnapshot; git: GitOverview | null; settings: AppSettings }>('/internal/vault/open', {
      method: 'POST',
      body: JSON.stringify({ path }),
    }),

  getTree: (search?: string, tag?: string) => {
    const qs = new URLSearchParams();
    if (search) qs.set('search', search);
    if (tag) qs.set('tag', tag);
    const suffix = qs.toString() ? `?${qs.toString()}` : '';
    return request<VaultSnapshot>(`/internal/vault/tree${suffix}`);
  },

  readFile: (path: string) =>
    request<{
      relativePath: string;
      fileName: string;
      html: string;
      meta: HtmlDocumentMeta;
      sizeBytes: number;
      lastModified: string;
    }>(`/internal/file?path=${encodeURIComponent(path)}`),

  createFile: (payload: { folder?: string; fileName: string; title?: string; templateId?: string }) =>
    request<{ path: string; vault: VaultSnapshot }>('/internal/file/create', {
      method: 'POST',
      body: JSON.stringify(payload),
    }),

  saveFile: (payload: { path: string; html: string; meta?: HtmlDocumentMeta }) =>
    request<{ success: boolean; path: string; meta: HtmlDocumentMeta | null }>('/internal/file/save', {
      method: 'PUT',
      body: JSON.stringify(payload),
    }),

  updateMeta: (payload: { path: string; meta: HtmlDocumentMeta; currentHtml?: string }) =>
    request<{ meta: HtmlDocumentMeta; html: string; vault: VaultSnapshot }>('/internal/file/meta', {
      method: 'PUT',
      body: JSON.stringify(payload),
    }),

  togglePin: (path: string, currentHtml?: string) =>
    request<{ meta: HtmlDocumentMeta; html: string; vault: VaultSnapshot }>('/internal/file/pin', {
      method: 'POST',
      body: JSON.stringify({ path, currentHtml }),
    }),

  duplicateFile: (path: string) =>
    request<{ path: string; vault: VaultSnapshot }>('/internal/file/duplicate', {
      method: 'POST',
      body: JSON.stringify({ path }),
    }),

  renameOrMove: (fromPath: string, toPath: string) =>
    request<{ fromPath: string; toPath: string; vault: VaultSnapshot }>('/internal/file/rename', {
      method: 'POST',
      body: JSON.stringify({ fromPath, toPath }),
    }),

  deletePath: (path: string) =>
    request<{ deleted: string; vault: VaultSnapshot }>(`/internal/file?path=${encodeURIComponent(path)}`, {
      method: 'DELETE',
    }),

  createFolder: (path: string) =>
    request<{ path: string; vault: VaultSnapshot }>('/internal/folder/create', {
      method: 'POST',
      body: JSON.stringify({ path }),
    }),

  openExternal: (path: string) =>
    request<{ success: boolean }>('/internal/file/open-external', {
      method: 'POST',
      body: JSON.stringify({ path }),
    }),

  revealInExplorer: (path: string) =>
    request<{ success: boolean }>('/internal/file/reveal', {
      method: 'POST',
      body: JSON.stringify({ path }),
    }),

  updatePreviewBuffer: (path: string, html: string) =>
    request<{ revision: number; url: string }>('/internal/preview/buffer', {
      method: 'PUT',
      body: JSON.stringify({ path, html }),
    }),

  clearPreviewBuffer: (path: string) =>
    request<{ success: boolean }>(`/internal/preview/buffer?path=${encodeURIComponent(path)}`, {
      method: 'DELETE',
    }),

  searchContent: (q: string, scope?: string | null) => {
    const qs = new URLSearchParams({ q });
    if (scope) qs.set('scope', scope);
    return request<{ results: SearchResult[] }>(`/internal/search?${qs.toString()}`);
  },

  scrapeUrl: (payload: { url: string; folder?: string; title?: string; tags?: string[]; description?: string }) =>
    request<{
      path: string;
      title: string;
      warning?: string | null;
      inlinedStylesheets: number;
      inlinedImages: number;
      vault: VaultSnapshot;
    }>('/internal/scrape', {
      method: 'POST',
      body: JSON.stringify(payload),
    }),

  gitOverview: () => request<GitOverview>('/internal/git/overview'),

  gitSaveConfig: (payload: {
    remoteUrl: string;
    token?: string;
    branch: string;
    authorName?: string;
    authorEmail?: string;
    autoCommit: boolean;
    autoCommitDelaySeconds: number;
    autoPullOnStartup: boolean;
    insecureTlsHosts: string[];
  }) =>
    request<{ success: boolean; message: string; overview: GitOverview }>('/internal/git/config', {
      method: 'POST',
      body: JSON.stringify(payload),
    }),

  gitCommit: (message: string) =>
    request<{ success: boolean; message: string; overview: GitOverview }>('/internal/git/commit', {
      method: 'POST',
      body: JSON.stringify({ message }),
    }),

  gitPull: () =>
    request<{
      success: boolean;
      message: string;
      insecureTlsSuggestion?: string | null;
      overview: GitOverview;
      vault: VaultSnapshot;
    }>('/internal/git/pull', { method: 'POST' }),

  gitPush: () =>
    request<{
      success: boolean;
      message: string;
      insecureTlsSuggestion?: string | null;
      overview: GitOverview;
    }>('/internal/git/push', { method: 'POST' }),

  gitAbortMerge: () =>
    request<{ success: boolean; message: string; overview: GitOverview; vault: VaultSnapshot }>(
      '/internal/git/abort-merge',
      { method: 'POST' }
    ),

  gitAllowTlsHost: (host: string) =>
    request<{ success: boolean; overview: GitOverview }>('/internal/git/allow-tls-host', {
      method: 'POST',
      body: JSON.stringify({ host }),
    }),

  gitLog: (count = 60) => request<{ commits: GitLogEntry[] }>(`/internal/git/log?count=${count}`),

  gitCommitDetail: (sha: string) =>
    request<GitCommitDetail>(`/internal/git/commit-detail?sha=${encodeURIComponent(sha)}`),

  gitDiff: (path: string) =>
    request<{ path: string; diff: string }>(`/internal/git/diff?path=${encodeURIComponent(path)}`),

  patchSettings: (patch: Partial<AppSettings>) =>
    request<AppSettings>('/internal/settings', {
      method: 'PUT',
      body: JSON.stringify(patch),
    }),

  openExternalTerminal: (shell: 'powershell' | 'cmd') =>
    request<{ success: boolean }>('/internal/terminal/open-external', {
      method: 'POST',
      body: JSON.stringify({ shell }),
    }),

  buildPreviewUrl: (relativePath: string, revision = 0) => {
    const boot = getBootConfig();
    const encoded = relativePath.split('/').map(encodeURIComponent).join('/');
    return `${boot.previewBaseUrl}/vault/${encoded}?v=${revision}`;
  },

  buildEventsWsUrl: () => {
    const boot = getBootConfig();
    const wsBase = boot.apiBaseUrl.replace(/^http/, 'ws');
    return `${wsBase}/internal/ws/events?token=${encodeURIComponent(boot.internalToken)}`;
  },

  buildTerminalWsUrl: (shell: string, cols: number, rows: number) => {
    const boot = getBootConfig();
    const wsBase = boot.apiBaseUrl.replace(/^http/, 'ws');
    return `${wsBase}/internal/ws/terminal?token=${encodeURIComponent(boot.internalToken)}&shell=${encodeURIComponent(shell)}&cols=${cols}&rows=${rows}`;
  },
};
