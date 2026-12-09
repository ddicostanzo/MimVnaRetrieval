using System.Net;
using Markdig;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;

namespace DocsBuilder;

/// <summary>Renders <c>```mermaid</c> fences as <c>&lt;pre class="mermaid"&gt;</c> with HTML-escaped text.</summary>
public sealed class MermaidExtension : IMarkdownExtension
{
    /// <summary>True when <paramref name="block"/> is a mermaid fence.</summary>
    public static bool IsMermaid(Block block) => block is FencedCodeBlock f && string.Equals(f.Info, "mermaid", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public void Setup(MarkdownPipelineBuilder pipeline) { }

    /// <inheritdoc />
    public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
    {
        if (renderer is not HtmlRenderer html) return;
        var existing = html.ObjectRenderers.FindExact<CodeBlockRenderer>();
        var replacement = new MermaidCodeBlockRenderer();
        if (existing != null)
        {
            replacement.OutputAttributesOnPre = existing.OutputAttributesOnPre;
            html.ObjectRenderers.Remove(existing);
        }
        html.ObjectRenderers.Add(replacement);
    }

    private sealed class MermaidCodeBlockRenderer : CodeBlockRenderer
    {
        protected override void Write(HtmlRenderer renderer, CodeBlock obj)
        {
            if (!IsMermaid(obj))
            {
                base.Write(renderer, obj);
                return;
            }
            renderer.EnsureLine();
            renderer.Write("<pre class=\"mermaid\">");
            renderer.Write(WebUtility.HtmlEncode(obj.Lines.ToString()));
            renderer.Write("\n</pre>\n");
        }
    }
}
