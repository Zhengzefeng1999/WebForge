import React, { useEffect, useRef } from 'react';
import * as monaco from 'monaco-editor/esm/vs/editor/editor.api';
import 'monaco-editor/esm/vs/editor/edcore.main';
import 'monaco-editor/esm/vs/basic-languages/html/html.contribution';
import 'monaco-editor/esm/vs/basic-languages/css/css.contribution';
import 'monaco-editor/esm/vs/basic-languages/javascript/javascript.contribution';
import 'monaco-editor/esm/vs/language/html/monaco.contribution';
import 'monaco-editor/esm/vs/language/css/monaco.contribution';
import 'monaco-editor/esm/vs/language/json/monaco.contribution';
import 'monaco-editor/esm/vs/language/typescript/monaco.contribution';
import editorWorker from 'monaco-editor/esm/vs/editor/editor.worker?worker';
import htmlWorker from 'monaco-editor/esm/vs/language/html/html.worker?worker';
import cssWorker from 'monaco-editor/esm/vs/language/css/css.worker?worker';
import tsWorker from 'monaco-editor/esm/vs/language/typescript/ts.worker?worker';
import jsonWorker from 'monaco-editor/esm/vs/language/json/json.worker?worker';
import { THEMES, type ThemeDefinition } from '../themes';

// 配置离线 Vite Web Workers（无需任何 CDN，单文件 exe 完全可用）
(self as unknown as { MonacoEnvironment?: monaco.Environment }).MonacoEnvironment = {
  getWorker(_moduleId: string, label: string) {
    if (label === 'html' || label === 'handlebars' || label === 'razor') return new htmlWorker();
    if (label === 'css' || label === 'scss' || label === 'less') return new cssWorker();
    if (label === 'typescript' || label === 'javascript') return new tsWorker();
    if (label === 'json') return new jsonWorker();
    return new editorWorker();
  },
};

let themesRegistered = false;
function ensureMonacoThemesRegistered() {
  if (themesRegistered) return;
  themesRegistered = true;

  for (const theme of THEMES) {
    const isLight = theme.mode === 'light';
    monaco.editor.defineTheme(`wf-${theme.id}`, {
      base: isLight ? 'vs' : 'vs-dark',
      inherit: true,
      rules: isLight
        ? [
            { token: 'comment', foreground: theme.vars.textMuted.slice(1), fontStyle: 'italic' },
            { token: 'tag', foreground: '8a5338' },
            { token: 'attribute.name', foreground: '517056' },
            { token: 'attribute.value', foreground: '4a688a' },
            { token: 'string', foreground: '4a688a' },
          ]
        : [
            { token: 'comment', foreground: theme.vars.textMuted.slice(1), fontStyle: 'italic' },
            { token: 'tag', foreground: 'f7768e' },
            { token: 'attribute.name', foreground: 'bb9af7' },
            { token: 'attribute.value', foreground: '9ece6a' },
            { token: 'string', foreground: '9ece6a' },
            { token: 'keyword', foreground: '7aa2f7' },
          ],
      colors: {
        'editor.background': theme.vars.bg,
        'editor.foreground': theme.vars.text,
        'editorLineNumber.foreground': theme.vars.textMuted,
        'editorLineNumber.activeForeground': theme.vars.accent,
        'editorCursor.foreground': theme.vars.accent,
        'editor.selectionBackground': isLight ? '#8d755d33' : '#7aa2f733',
        'editor.lineHighlightBackground': isLight ? '#00000008' : '#ffffff08',
        'editorIndentGuide.background1': isLight ? '#00000012' : '#ffffff10',
        'editorWidget.background': theme.vars.surface,
        'editorWidget.border': theme.vars.borderStrong,
        'scrollbarSlider.background': isLight ? '#00000020' : '#ffffff1c',
        'scrollbarSlider.hoverBackground': isLight ? '#00000035' : '#ffffff30',
      },
    });
  }
}

interface MonacoCodeEditorProps {
  tabPath: string;
  content: string;
  externalVersion: number; // 外部强制同步版本号（如保存元信息/Pull 重载时递增）
  openTabPaths: string[];
  theme: ThemeDefinition;
  fontSize: number;
  wordWrap: boolean;
  minimap: boolean;
  visible: boolean;
  readOnly?: boolean;
  formatTick?: number;
  highlightQuery?: string;
  onChange: (path: string, newContent: string) => void;
  onSaveShortcut: () => void;
  onCursorChange: (line: number, column: number) => void;
}

export const MonacoCodeEditor: React.FC<MonacoCodeEditorProps> = ({
  tabPath,
  content,
  externalVersion,
  openTabPaths,
  theme,
  fontSize,
  wordWrap,
  minimap,
  visible,
  readOnly = false,
  formatTick = 0,
  highlightQuery,
  onChange,
  onSaveShortcut,
  onCursorChange,
}) => {
  const containerRef = useRef<HTMLDivElement>(null);
  const editorRef = useRef<monaco.editor.IStandaloneCodeEditor | null>(null);
  const modelsRef = useRef<Map<string, monaco.editor.ITextModel>>(new Map());
  const viewStatesRef = useRef<Map<string, monaco.editor.ICodeEditorViewState | null>>(new Map());
  const currentPathRef = useRef<string>(tabPath);
  const suppressChangeRef = useRef<boolean>(false);

  const onChangeRef = useRef(onChange);
  const onSaveRef = useRef(onSaveShortcut);
  const onCursorRef = useRef(onCursorChange);
  onChangeRef.current = onChange;
  onSaveRef.current = onSaveShortcut;
  onCursorRef.current = onCursorChange;

  // 创建唯一 Monaco 实例
  useEffect(() => {
    if (!containerRef.current) return;
    ensureMonacoThemesRegistered();

    const editor = monaco.editor.create(containerRef.current, {
      language: 'html',
      theme: `wf-${theme.id}`,
      fontSize,
      fontFamily: "'Cascadia Code', 'JetBrains Mono', 'Consolas', 'Microsoft YaHei', monospace",
      fontLigatures: true,
      lineNumbers: 'on',
      lineHeight: 22,
      padding: { top: 12, bottom: 24 },
      minimap: { enabled: minimap, scale: 1, showSlider: 'mouseover' },
      wordWrap: wordWrap ? 'on' : 'off',
      tabSize: 2,
      insertSpaces: true,
      bracketPairColorization: { enabled: true },
      autoClosingBrackets: 'always',
      autoClosingQuotes: 'always',
      linkedEditing: true,
      readOnly,
      folding: true,
      renderWhitespace: 'selection',
      scrollBeyondLastLine: false,
      automaticLayout: true,
      smoothScrolling: true,
      cursorBlinking: 'smooth',
      cursorSmoothCaretAnimation: 'on',
      renderLineHighlight: 'all',
    });

    editorRef.current = editor;

    editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.KeyS, () => {
      onSaveRef.current();
    });

    const changeDisp = editor.onDidChangeModelContent(() => {
      if (suppressChangeRef.current) return;
      const model = editor.getModel();
      if (!model) return;
      onChangeRef.current(currentPathRef.current, model.getValue());
    });

    const cursorDisp = editor.onDidChangeCursorPosition((e) => {
      onCursorRef.current(e.position.lineNumber, e.position.column);
    });

    return () => {
      changeDisp.dispose();
      cursorDisp.dispose();
      for (const m of modelsRef.current.values()) m.dispose();
      modelsRef.current.clear();
      viewStatesRef.current.clear();
      editor.dispose();
      editorRef.current = null;
    };
  }, []);

  // 按标签页切换独立 ITextModel（完整保留每个标签的 Undo/Redo 栈、光标、折叠与滚动位置）
  useEffect(() => {
    const editor = editorRef.current;
    if (!editor) return;

    const prevPath = currentPathRef.current;
    if (prevPath && prevPath !== tabPath) {
      viewStatesRef.current.set(prevPath, editor.saveViewState());
    }
    currentPathRef.current = tabPath;

    let model = modelsRef.current.get(tabPath);
    if (!model || model.isDisposed()) {
      const uri = monaco.Uri.parse(`inmemory://webforge/${encodeURIComponent(tabPath)}`);
      const existing = monaco.editor.getModel(uri);
      if (existing) existing.dispose();
      model = monaco.editor.createModel(content, 'html', uri);
      modelsRef.current.set(tabPath, model);
    }

    if (editor.getModel() !== model) {
      suppressChangeRef.current = true;
      editor.setModel(model);
      suppressChangeRef.current = false;

      const savedState = viewStatesRef.current.get(tabPath);
      if (savedState) editor.restoreViewState(savedState);
    }

    const pos = editor.getPosition();
    if (pos) onCursorRef.current(pos.lineNumber, pos.column);
  }, [tabPath]);

  // 外部更新（如元数据修改 / Git Pull 重载）同步到当前 model，不破坏其他标签
  useEffect(() => {
    const model = modelsRef.current.get(tabPath);
    if (!model || model.isDisposed()) return;
    if (model.getValue() !== content) {
      suppressChangeRef.current = true;
      const fullRange = model.getFullModelRange();
      model.pushEditOperations([], [{ range: fullRange, text: content }], () => null);
      suppressChangeRef.current = false;
    }
  }, [externalVersion, tabPath]);

  // 清理已关闭标签页的 Model 防止内存泄漏
  useEffect(() => {
    const openSet = new Set(openTabPaths);
    for (const [path, model] of modelsRef.current.entries()) {
      if (!openSet.has(path)) {
        model.dispose();
        modelsRef.current.delete(path);
        viewStatesRef.current.delete(path);
      }
    }
  }, [openTabPaths]);

  // 主题、字号、自动换行、Minimap 实时生效
  useEffect(() => {
    ensureMonacoThemesRegistered();
    monaco.editor.setTheme(`wf-${theme.id}`);
  }, [theme.id]);

  useEffect(() => {
    editorRef.current?.updateOptions({
      fontSize,
      readOnly,
      wordWrap: wordWrap ? 'on' : 'off',
      minimap: { enabled: minimap, scale: 1, showSlider: 'mouseover' },
    });
  }, [fontSize, readOnly, wordWrap, minimap]);

  useEffect(() => {
    if (visible) {
      requestAnimationFrame(() => editorRef.current?.layout());
    }
  }, [visible]);

  useEffect(() => {
    if (!formatTick || !visible) return;
    void editorRef.current?.getAction('editor.action.formatDocument')?.run();
  }, [formatTick, visible]);

  useEffect(() => {
    if (!visible || !highlightQuery?.trim()) return;
    const editor = editorRef.current;
    const model = editor?.getModel();
    if (!editor || !model) return;
    const matches = model.findMatches(highlightQuery.trim(), true, false, false, null, false, 1);
    if (matches.length > 0) {
      editor.setSelection(matches[0].range);
      editor.revealRangeInCenter(matches[0].range);
    }
  }, [highlightQuery, tabPath, visible]);

  return <div ref={containerRef} className="h-full w-full overflow-hidden" />;
};
