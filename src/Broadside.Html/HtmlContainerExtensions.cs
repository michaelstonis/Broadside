using System.Diagnostics.CodeAnalysis;
using Broadside.Html.Layout;
using Broadside.Layout.Flow;

namespace Broadside.Html;

/// <summary>Adds HTML to a container of the document builder: <c>content.Html("&lt;p&gt;...&lt;/p&gt;")</c>.</summary>
/// <remarks>ISO 32000-2 §14.8 (tagged PDF). See <see cref="HtmlConverter"/> for the subset.</remarks>
[SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "C# 14 extension blocks, which the analyzer sees as nested types.")]
public static class HtmlContainerExtensions
{
    /// <summary>The entry points on a container.</summary>
    /// <param name="container">The container to add to.</param>
    extension(ContainerBuilder container)
    {
        /// <summary>
        /// Adds the body of <paramref name="html"/> (a fragment or a whole document) to the container, styled by its CSS. The page, the
        /// title and the other metadata stay the document's: <c>@page</c> rules and <c>title</c> are not applied.
        /// </summary>
        /// <param name="html">The HTML.</param>
        /// <param name="options">The conversion options, or null for <see cref="HtmlOptions.Default"/>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="html"/> is null.</exception>
        /// <remarks>ISO 32000-2 §14.8 (tagged PDF).</remarks>
        public void Html(string html, HtmlOptions? options = null)
        {
            ArgumentNullException.ThrowIfNull(html);
            var conversion = new HtmlConversion(html, options ?? HtmlOptions.Default);
            conversion.BuildFragment(container);
            conversion.Report.Flush(container.Document);
        }
    }
}
