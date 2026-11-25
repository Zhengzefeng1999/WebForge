export interface ThemeDefinition {
  id: string;
  name: string;
  subtitle: string;
  mode: 'dark' | 'light';
  swatches: [string, string, string];
  vars: {
    bg: string;
    sidebar: string;
    surface: string;
    surface2: string;
    hover: string;
    border: string;
    borderStrong: string;
    text: string;
    textDim: string;
    textMuted: string;
    accent: string;
    accentHover: string;
    accentFg: string;
    accentSoft: string;
    accent2: string;
    success: string;
    warning: string;
    error: string;
  };
  xterm: {
    background: string;
    foreground: string;
    cursor: string;
    selectionBackground: string;
    black: string;
    red: string;
    green: string;
    yellow: string;
    blue: string;
    magenta: string;
    cyan: string;
    white: string;
  };
}

export const THEMES: ThemeDefinition[] = [
  {
    id: 'aurora-dark',
    name: '极光暗夜',
    subtitle: 'Tokyo Night 蓝紫',
    mode: 'dark',
    swatches: ['#161722', '#222639', '#7aa2f7'],
    vars: {
      bg: '#161722',
      sidebar: '#1b1d2b',
      surface: '#222639',
      surface2: '#2b3048',
      hover: 'rgba(122, 162, 247, 0.11)',
      border: 'rgba(130, 148, 200, 0.14)',
      borderStrong: 'rgba(130, 148, 200, 0.28)',
      text: '#d5dcf7',
      textDim: '#8e98bf',
      textMuted: '#5b6489',
      accent: '#7aa2f7',
      accentHover: '#92b4ff',
      accentFg: '#0f1320',
      accentSoft: 'rgba(122, 162, 247, 0.16)',
      accent2: '#bb9af7',
      success: '#9ece6a',
      warning: '#e0af68',
      error: '#f7768e',
    },
    xterm: {
      background: '#161722',
      foreground: '#d5dcf7',
      cursor: '#7aa2f7',
      selectionBackground: 'rgba(122, 162, 247, 0.30)',
      black: '#1d202f',
      red: '#f7768e',
      green: '#9ece6a',
      yellow: '#e0af68',
      blue: '#7aa2f7',
      magenta: '#bb9af7',
      cyan: '#7dcfff',
      white: '#c0caf5',
    },
  },
  {
    id: 'forest-dark',
    name: '森林幽暗',
    subtitle: '深林松影绿',
    mode: 'dark',
    swatches: ['#151915', '#202720', '#7cc77c'],
    vars: {
      bg: '#151915',
      sidebar: '#1a201a',
      surface: '#212921',
      surface2: '#2b352b',
      hover: 'rgba(124, 199, 124, 0.11)',
      border: 'rgba(138, 178, 138, 0.14)',
      borderStrong: 'rgba(138, 178, 138, 0.28)',
      text: '#d3e2cf',
      textDim: '#8ca187',
      textMuted: '#5a6d56',
      accent: '#7cc77c',
      accentHover: '#93d693',
      accentFg: '#0f170f',
      accentSoft: 'rgba(124, 199, 124, 0.16)',
      accent2: '#a3d9a5',
      success: '#9fd472',
      warning: '#d9be69',
      error: '#e07a84',
    },
    xterm: {
      background: '#151915',
      foreground: '#d3e2cf',
      cursor: '#7cc77c',
      selectionBackground: 'rgba(124, 199, 124, 0.28)',
      black: '#1c231c',
      red: '#e07a84',
      green: '#7cc77c',
      yellow: '#d9be69',
      blue: '#79b8c7',
      magenta: '#b89ad4',
      cyan: '#7cc7b0',
      white: '#d3e2cf',
    },
  },
  {
    id: 'ocean-dark',
    name: '深海暗蓝',
    subtitle: '深渊青蓝调',
    mode: 'dark',
    swatches: ['#13191e', '#1c2830', '#4fd1d6'],
    vars: {
      bg: '#13191e',
      sidebar: '#172027',
      surface: '#1d2932',
      surface2: '#253642',
      hover: 'rgba(79, 209, 214, 0.11)',
      border: 'rgba(104, 165, 190, 0.16)',
      borderStrong: 'rgba(104, 165, 190, 0.30)',
      text: '#cce4f0',
      textDim: '#7fa3b5',
      textMuted: '#4e6f80',
      accent: '#4fd1d6',
      accentHover: '#6ee0e4',
      accentFg: '#0b181c',
      accentSoft: 'rgba(79, 209, 214, 0.16)',
      accent2: '#75b8ff',
      success: '#6ec993',
      warning: '#d6ae5e',
      error: '#e06c7e',
    },
    xterm: {
      background: '#13191e',
      foreground: '#cce4f0',
      cursor: '#4fd1d6',
      selectionBackground: 'rgba(79, 209, 214, 0.28)',
      black: '#18222a',
      red: '#e06c7e',
      green: '#6ec993',
      yellow: '#d6ae5e',
      blue: '#65b2f0',
      magenta: '#b292e8',
      cyan: '#4fd1d6',
      white: '#cce4f0',
    },
  },
  {
    id: 'sunset-dark',
    name: '暮光暖暗',
    subtitle: '落日琥珀炭黑',
    mode: 'dark',
    swatches: ['#1b1715', '#27211d', '#eb9c63'],
    vars: {
      bg: '#1b1715',
      sidebar: '#211c19',
      surface: '#2a2420',
      surface2: '#362e28',
      hover: 'rgba(235, 156, 99, 0.12)',
      border: 'rgba(186, 152, 124, 0.16)',
      borderStrong: 'rgba(186, 152, 124, 0.30)',
      text: '#ebe0d0',
      textDim: '#ab9984',
      textMuted: '#736455',
      accent: '#eb9c63',
      accentHover: '#f5b17f',
      accentFg: '#1f140d',
      accentSoft: 'rgba(235, 156, 99, 0.18)',
      accent2: '#e6b873',
      success: '#9ec26e',
      warning: '#e0b865',
      error: '#e67d80',
    },
    xterm: {
      background: '#1b1715',
      foreground: '#ebe0d0',
      cursor: '#eb9c63',
      selectionBackground: 'rgba(235, 156, 99, 0.28)',
      black: '#241e1b',
      red: '#e67d80',
      green: '#9ec26e',
      yellow: '#e0b865',
      blue: '#7fa8d4',
      magenta: '#c997c7',
      cyan: '#7bbfb5',
      white: '#ebe0d0',
    },
  },
  {
    id: 'morandi-beige',
    name: '莫兰迪浅米',
    subtitle: '温润亚麻浅色',
    mode: 'light',
    swatches: ['#f6f3ee', '#ece7df', '#8d755d'],
    vars: {
      bg: '#f6f3ee',
      sidebar: '#efebe4',
      surface: '#ffffff',
      surface2: '#e6e0d6',
      hover: 'rgba(141, 117, 93, 0.10)',
      border: 'rgba(110, 96, 82, 0.15)',
      borderStrong: 'rgba(110, 96, 82, 0.28)',
      text: '#342e29',
      textDim: '#696056',
      textMuted: '#998f84',
      accent: '#8d755d',
      accentHover: '#78624c',
      accentFg: '#ffffff',
      accentSoft: 'rgba(141, 117, 93, 0.14)',
      accent2: '#a68c72',
      success: '#5f8753',
      warning: '#b58638',
      error: '#c25d58',
    },
    xterm: {
      background: '#f6f3ee',
      foreground: '#342e29',
      cursor: '#8d755d',
      selectionBackground: 'rgba(141, 117, 93, 0.24)',
      black: '#342e29',
      red: '#b84c48',
      green: '#537a47',
      yellow: '#a87828',
      blue: '#4f7396',
      magenta: '#88618c',
      cyan: '#497d7a',
      white: '#d9d2c7',
    },
  },
  {
    id: 'morandi-sage',
    name: '莫兰迪灰绿',
    subtitle: '鼠尾草清雅浅色',
    mode: 'light',
    swatches: ['#f1f4ee', '#e6ebe2', '#5f8058'],
    vars: {
      bg: '#f1f4ee',
      sidebar: '#e8ede4',
      surface: '#ffffff',
      surface2: '#dde4d8',
      hover: 'rgba(95, 128, 88, 0.10)',
      border: 'rgba(84, 108, 79, 0.15)',
      borderStrong: 'rgba(84, 108, 79, 0.28)',
      text: '#283326',
      textDim: '#566952',
      textMuted: '#849680',
      accent: '#5f8058',
      accentHover: '#4e6d48',
      accentFg: '#ffffff',
      accentSoft: 'rgba(95, 128, 88, 0.14)',
      accent2: '#7a9e73',
      success: '#4f854d',
      warning: '#a8893c',
      error: '#bd5c5c',
    },
    xterm: {
      background: '#f1f4ee',
      foreground: '#283326',
      cursor: '#5f8058',
      selectionBackground: 'rgba(95, 128, 88, 0.24)',
      black: '#283326',
      red: '#b54d4d',
      green: '#4b7a47',
      yellow: '#9c7c2c',
      blue: '#4b708f',
      magenta: '#805d85',
      cyan: '#427870',
      white: '#d2dacd',
    },
  },
  {
    id: 'morandi-charcoal',
    name: '莫兰迪暗灰',
    subtitle: '沉静暖炭灰',
    mode: 'dark',
    swatches: ['#1f1d1a', '#2b2824', '#b5a894'],
    vars: {
      bg: '#1f1d1a',
      sidebar: '#25231f',
      surface: '#2e2b27',
      surface2: '#393530',
      hover: 'rgba(181, 168, 148, 0.12)',
      border: 'rgba(168, 158, 144, 0.16)',
      borderStrong: 'rgba(168, 158, 144, 0.28)',
      text: '#dfd9cf',
      textDim: '#a1988c',
      textMuted: '#6e665c',
      accent: '#b5a894',
      accentHover: '#c7bba8',
      accentFg: '#1b1916',
      accentSoft: 'rgba(181, 168, 148, 0.18)',
      accent2: '#c4b097',
      success: '#8fb07a',
      warning: '#cfa963',
      error: '#cf7c7c',
    },
    xterm: {
      background: '#1f1d1a',
      foreground: '#dfd9cf',
      cursor: '#b5a894',
      selectionBackground: 'rgba(181, 168, 148, 0.28)',
      black: '#282521',
      red: '#cf7c7c',
      green: '#8fb07a',
      yellow: '#cfa963',
      blue: '#84a2bd',
      magenta: '#b594b3',
      cyan: '#7ea8a2',
      white: '#dfd9cf',
    },
  },
  {
    id: 'morandi-slate',
    name: '莫兰迪灰蓝',
    subtitle: '雾蓝岩板暗色',
    mode: 'dark',
    swatches: ['#1c2024', '#262b31', '#8ba4bd'],
    vars: {
      bg: '#1c2024',
      sidebar: '#21262b',
      surface: '#282e35',
      surface2: '#323942',
      hover: 'rgba(139, 164, 189, 0.12)',
      border: 'rgba(142, 162, 184, 0.16)',
      borderStrong: 'rgba(142, 162, 184, 0.30)',
      text: '#d4dce6',
      textDim: '#92a0b0',
      textMuted: '#636f7d',
      accent: '#8ba4bd',
      accentHover: '#a2b8cf',
      accentFg: '#14191e',
      accentSoft: 'rgba(139, 164, 189, 0.18)',
      accent2: '#a4b5d1',
      success: '#88ad82',
      warning: '#cfb06e',
      error: '#cf7c82',
    },
    xterm: {
      background: '#1c2024',
      foreground: '#d4dce6',
      cursor: '#8ba4bd',
      selectionBackground: 'rgba(139, 164, 189, 0.28)',
      black: '#242a30',
      red: '#cf7c82',
      green: '#88ad82',
      yellow: '#cfb06e',
      blue: '#8ba4bd',
      magenta: '#ae96bd',
      cyan: '#7db0b5',
      white: '#d4dce6',
    },
  },
];

export function getThemeById(id?: string): ThemeDefinition {
  return THEMES.find((t) => t.id === id) ?? THEMES[0];
}

export function applyThemeToDocument(theme: ThemeDefinition) {
  const root = document.documentElement;
  root.dataset.theme = theme.id;
  root.dataset.mode = theme.mode;
  const v = theme.vars;
  root.style.setProperty('--wf-bg', v.bg);
  root.style.setProperty('--wf-sidebar', v.sidebar);
  root.style.setProperty('--wf-surface', v.surface);
  root.style.setProperty('--wf-surface-2', v.surface2);
  root.style.setProperty('--wf-hover', v.hover);
  root.style.setProperty('--wf-border', v.border);
  root.style.setProperty('--wf-border-strong', v.borderStrong);
  root.style.setProperty('--wf-text', v.text);
  root.style.setProperty('--wf-text-dim', v.textDim);
  root.style.setProperty('--wf-text-muted', v.textMuted);
  root.style.setProperty('--wf-accent', v.accent);
  root.style.setProperty('--wf-accent-hover', v.accentHover);
  root.style.setProperty('--wf-accent-fg', v.accentFg);
  root.style.setProperty('--wf-accent-soft', v.accentSoft);
  root.style.setProperty('--wf-accent-2', v.accent2);
  root.style.setProperty('--wf-success', v.success);
  root.style.setProperty('--wf-warning', v.warning);
  root.style.setProperty('--wf-error', v.error);
}
