using System.Text;

namespace WebForge.Core.Services;

/// <summary>
/// HTML 模板管理。提供精致的内建模板，也支持从 Vault 的 _templates/ 目录加载自定义模板。
/// </summary>
public static class TemplateService
{
    public record TemplateDescriptor(string Id, string Name, string Description, bool IsCustom);

    private const string ArticleTemplate = """"
        <!DOCTYPE html>
        <html lang="zh-CN">
        <head>
            <meta charset="UTF-8">
            <meta name="viewport" content="width=device-width, initial-scale=1.0">
            <title>{{TITLE}}</title>
            <style>
                :root { color-scheme: light dark; }
                body {
                    font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", "PingFang SC", "Microsoft YaHei", sans-serif;
                    max-width: 780px;
                    margin: 0 auto;
                    padding: 2.5rem 1.75rem 4rem;
                    line-height: 1.75;
                    color: #1f2328;
                    background: #ffffff;
                }
                h1 { font-size: 2rem; font-weight: 700; letter-spacing: -0.02em; margin: 0 0 0.75rem; }
                .subtitle { color: #656d76; font-size: 0.95rem; margin: 0 0 2rem; }
                h2 { font-size: 1.35rem; margin: 2.25rem 0 0.75rem; padding-bottom: 0.4rem; border-bottom: 1px solid #eaeef2; }
                p { margin: 0.9rem 0; }
                pre { background: #f6f8fa; padding: 1rem 1.2rem; border-radius: 8px; overflow-x: auto; border: 1px solid #e5e9ef; }
                code { font-family: "Cascadia Code", "JetBrains Mono", Consolas, monospace; font-size: 0.9em; }
                img { max-width: 100%; height: auto; border-radius: 8px; }
                blockquote {
                    border-left: 3px solid #6366f1;
                    margin: 1.25rem 0;
                    padding: 0.6rem 1.1rem;
                    background: #f8f9fc;
                    color: #4b5563;
                    border-radius: 0 6px 6px 0;
                }
            </style>
        </head>
        <body>
            <h1>{{TITLE}}</h1>
            <p class="subtitle">创建于 {{DATE}}</p>
            <p>开始编写你的内容...</p>
        </body>
        </html>
        """";

    private const string CardNotesTemplate = """"
        <!DOCTYPE html>
        <html lang="zh-CN">
        <head>
            <meta charset="UTF-8">
            <meta name="viewport" content="width=device-width, initial-scale=1.0">
            <title>{{TITLE}}</title>
            <style>
                * { box-sizing: border-box; }
                body {
                    margin: 0;
                    font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", "PingFang SC", "Microsoft YaHei", sans-serif;
                    background: #f5f6f8;
                    color: #1e2430;
                    padding: 2rem 1.25rem;
                }
                .wrap { max-width: 960px; margin: 0 auto; }
                header { margin-bottom: 1.75rem; }
                header h1 { margin: 0 0 0.4rem; font-size: 1.9rem; letter-spacing: -0.02em; }
                header p { margin: 0; color: #64748b; }
                .grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(260px, 1fr)); gap: 1rem; }
                .card {
                    background: #fff;
                    border: 1px solid #e5e7eb;
                    border-radius: 12px;
                    padding: 1.25rem;
                    box-shadow: 0 1px 3px rgba(15, 23, 42, 0.04);
                }
                .card h2 { margin: 0 0 0.5rem; font-size: 1.05rem; color: #3b82f6; }
                .card p { margin: 0; line-height: 1.65; color: #475569; font-size: 0.94rem; }
            </style>
        </head>
        <body>
            <div class="wrap">
                <header>
                    <h1>{{TITLE}}</h1>
                    <p>{{DATE}} · 卡片式知识笔记</p>
                </header>
                <div class="grid">
                    <section class="card">
                        <h2>核心要点</h2>
                        <p>在此记录最重要的结论或概念。</p>
                    </section>
                    <section class="card">
                        <h2>参考资料</h2>
                        <p>整理相关链接、出处与延伸阅读。</p>
                    </section>
                </div>
            </div>
        </body>
        </html>
        """";

    private const string BlankTemplate = """"
        <!DOCTYPE html>
        <html lang="zh-CN">
        <head>
            <meta charset="UTF-8">
            <meta name="viewport" content="width=device-width, initial-scale=1.0">
            <title>{{TITLE}}</title>
        </head>
        <body>

        </body>
        </html>
        """";

    public static string GetDefaultTemplate(string title = "未命名")
        => RenderTemplate(ArticleTemplate, title);

    public static string GetTemplate(string vaultPath, string? templateId, string title = "未命名")
    {
        if (string.IsNullOrWhiteSpace(templateId) || templateId is "builtin:article" or "默认模板.html")
            return RenderTemplate(ArticleTemplate, title);
        if (templateId == "builtin:cards")
            return RenderTemplate(CardNotesTemplate, title);
        if (templateId == "builtin:blank")
            return RenderTemplate(BlankTemplate, title);

        var fileName = templateId.StartsWith("custom:", StringComparison.Ordinal)
            ? templateId["custom:".Length..]
            : templateId;

        var templatesDir = Path.GetFullPath(Path.Combine(vaultPath, "_templates"));
        var candidate = Path.GetFullPath(Path.Combine(templatesDir, fileName));
        if (candidate.StartsWith(templatesDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && File.Exists(candidate))
        {
            var raw = File.ReadAllText(candidate, Encoding.UTF8);
            return RenderTemplate(raw, title);
        }

        return RenderTemplate(ArticleTemplate, title);
    }

    public static List<TemplateDescriptor> ListTemplates(string vaultPath)
    {
        var list = new List<TemplateDescriptor>
        {
            new("builtin:article", "简洁文档", "适合阅读、笔记与长文排版", false),
            new("builtin:cards", "卡片笔记", "网格卡片布局，适合知识整理", false),
            new("builtin:blank", "空白 HTML5", "最小化 HTML5 骨架", false),
        };

        var templatesDir = Path.Combine(vaultPath, "_templates");
        if (Directory.Exists(templatesDir))
        {
            foreach (var file in Directory.EnumerateFiles(templatesDir, "*.html").OrderBy(f => f))
            {
                var name = Path.GetFileName(file);
                if (!string.IsNullOrEmpty(name))
                {
                    list.Add(new TemplateDescriptor(
                        $"custom:{name}",
                        Path.GetFileNameWithoutExtension(name),
                        $"来自 _templates/{name}",
                        true));
                }
            }
        }

        return list;
    }

    private static string RenderTemplate(string template, string title)
        => template
            .Replace("{{TITLE}}", EscapeHtml(title))
            .Replace("{{DATE}}", DateTime.Now.ToString("yyyy-MM-dd"));

    private static string EscapeHtml(string s) =>
        s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}
