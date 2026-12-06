export interface BootConfig {
  apiBaseUrl: string;
  internalToken: string;
  previewBaseUrl: string;
  apiPort: number;
  version: string;
  maximized: boolean;
}

export interface AppSettings {
  lastVaultPath?: string | null;
  recentVaults: string[];
  themeIndex: number;
  themeId: string;
  viewMode: 'source' | 'split' | 'preview';
  windowWidth: number;
  windowHeight: number;
  windowLeft?: number | null;
  windowTop?: number | null;
  windowMaximized: boolean;
  sidebarWidth: number;
  sidebarCollapsed: boolean;
  terminalHeight: number;
  terminalShell: 'powershell' | 'cmd';
  editorFontSize: number;
  editorWordWrap: boolean;
  editorMinimap: boolean;
  previewViewport: 'desktop' | 'tablet' | 'mobile';
  splitRatio?: number;
  sidebarSort?: 'name' | 'modified';
  previewZoom?: number;
}

export interface HtmlDocumentMeta {
  id: string;
  title: string;
  sourceUrl?: string | null;
  tags: string[];
  created: string;
  modified: string;
  pinned: boolean;
  description?: string | null;
}

export interface VaultFileInfo {
  relativePath: string;
  fileName: string;
  isDirectory: boolean;
  title?: string | null;
  description?: string | null;
  sourceUrl?: string | null;
  tags: string[];
  pinned: boolean;
  lastModified: string;
  sizeBytes: number;
}

export interface VaultTreeNode {
  name: string;
  fileName: string;
  relativePath: string;
  isDirectory: boolean;
  isPinned: boolean;
  tags: string[];
  lastModified: string;
  sizeBytes: number;
  children: VaultTreeNode[];
  fileInfo?: VaultFileInfo | null;
}

export interface TagEntry {
  name: string;
  fileCount: number;
  color: string;
}

export interface TemplateDescriptor {
  id: string;
  name: string;
  description: string;
  isCustom: boolean;
}

export interface VaultSnapshot {
  isOpen: boolean;
  vaultId?: string | null;
  vaultPath: string;
  vaultName: string;
  fileCount: number;
  tree: VaultTreeNode[];
  files: VaultFileInfo[];
  tags: TagEntry[];
  folders: string[];
  templates: TemplateDescriptor[];
  recentFiles: string[];
  sourceRepoWarning?: string | null;
  autoCommit: boolean;
  autoCommitDelaySeconds: number;
  autoPullOnStartup: boolean;
}

export interface SearchResult {
  fileInfo: VaultFileInfo;
  snippet: string;
  matchStart: number;
  matchLength: number;
  matchCount: number;
}

export interface GitStatusEntry {
  filePath: string;
  status: string;
  statusCode: 'M' | 'A' | 'D' | 'R' | '?' | 'U' | string;
  isStaged: boolean;
  displayText: string;
}

export interface GitLogEntry {
  sha: string;
  shortSha: string;
  message: string;
  fullMessage: string;
  author: string;
  when: string;
  whenDisplay: string;
}

export interface GitCommitFileChange {
  path: string;
  status: string;
  linesAdded: number;
  linesDeleted: number;
}

export interface GitCommitDetail {
  sha: string;
  shortSha: string;
  message: string;
  author: string;
  email: string;
  whenDisplay: string;
  files: GitCommitFileChange[];
  diffPatch: string;
}

export interface GitOverview {
  mergeInProgress: boolean;
  isRepository: boolean;
  isConfigured: boolean;
  hasSavedToken: boolean;
  remoteUrl: string;
  branch: string;
  currentBranch: string;
  authorName: string;
  authorEmail: string;
  insecureTlsHosts: string[];
  hasConflicts: boolean;
  conflictedFiles: string[];
  changes: GitStatusEntry[];
  aheadBy: number;
  behindBy: number;
  trackedLocalStateFiles: string[];
  sourceRepoGuardMessage?: string | null;
}

export interface OpenTab {
  path: string;
  fileName: string;
  title: string;
  content: string;
  savedContent: string;
  meta: HtmlDocumentMeta;
  isDirty: boolean;
  sizeBytes: number;
  lastModified: string;
  version: string;
  diskChanged?: 'modified' | 'missing';
  previewFragment?: string;
  previewRevision: number;
  highlightQuery?: string;
  contentLoaded?: boolean;
}

export interface SavedDocument {
  path: string;
  html: string;
  version: string;
  sizeBytes: number;
  lastModified: string;
  meta: HtmlDocumentMeta;
  vault?: VaultSnapshot;
}

export interface ImportResult {
  imported: string[];
  skipped: { fileName: string; reason: string }[];
  warnings: string[];
  targetFolder: string;
}

export interface BootstrapResponse {
  version: string;
  apiPort: number;
  previewBaseUrl: string;
  settings: AppSettings;
  vault: VaultSnapshot;
  git: GitOverview | null;
}

export interface UpdateInfo {
  currentVersion: string;
  latestVersion: string;
  available: boolean;
  canInstall: boolean;
  packageBytes?: number | null;
  releaseUrl: string;
}

export interface ToastItem {
  id: string;
  kind: 'info' | 'success' | 'warning' | 'error';
  title: string;
  detail?: string;
}
