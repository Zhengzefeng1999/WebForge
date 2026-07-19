using System.Text;

namespace WebForge.Core.Services;

/// <summary>
/// HTML 模板管理。提供内建默认模板，也可从 _templates/ 目录加载。
/// </summary>
public static class TemplateService
{
    private const string DefaultTemplate = """"
        <!DOCTYPE html>
        <html lang="zh-CN">
        <head>
            <meta charset="UTF-8">
            <meta name="viewport" content="width=device-width, initial-scale=1.0">
            <title>{{TITLE}}</title>
            <style>
                body {
                    font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", "Microsoft YaHei", sans-serif;
                    max-width: 800px;
                    margin: 0 auto;
                    padding: 2rem;
                    line-height: 1.6;
                    color: #333;
                }
                pre { background: #f5f5f5; padding: 1rem; border-radius: 6px; overflow-x: auto; }
                code { font-family: "Fira Code", "Cascadia Code", Consolas, monospace; }
                img { max-width: 100%; height: auto; }
                blockquote {
                    border-left: 3px solid #769ff0;
                    margin: 0;
                    padding: 0.5rem 1rem;
                    color: #666;
                }
            </style>
        </head>
        <body>
            <h1>{{TITLE}}</h1>
            <p>开始编写你的内容...</p>
        </body>
        </html>
        """";

    /// <summary>
    /// 获取默认模板（填充标题）。
    /// </summary>
    public static string GetDefaultTemplate(string title = "未命名")
    {
        return DefaultTemplate.Replace("{{TITLE}}", EscapeHtml(title));
    }

    /// <summary>
    /// 从 _templates 目录获取指定模板。
    /// </summary>
    public static string GetTemplate(string vaultPath, string templateName)
    {
        var templatesDir = Path.Combine(vaultPath, "_templates");
        var templatePath = Path.Combine(templatesDir, templateName);

        if (File.Exists(templatePath))
            return File.ReadAllText(templatePath, Encoding.UTF8);

        // 回退到默认模板
        return GetDefaultTemplate();
    }

    /// <summary>
    /// 列出 _templates 目录中所有可用模板。
    /// </summary>
    public static List<string> ListTemplates(string vaultPath)
    {
        var templatesDir = Path.Combine(vaultPath, "_templates");
        if (!Directory.Exists(templatesDir)) return ["默认模板.html"];

        var templates = Directory.EnumerateFiles(templatesDir, "*.html")
            .Select(Path.GetFileName)
            .Where(f => f != null)
            .Cast<string>()
            .ToList();

        templates.Insert(0, "默认模板.html");
        return templates;
    }

    private static string EscapeHtml(string s) =>
        s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}
