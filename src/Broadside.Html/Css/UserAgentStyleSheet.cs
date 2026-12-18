namespace Broadside.Html.Css;

/// <summary>The converter's default style sheet: the print-relevant part of the rendering rules every browser applies.</summary>
/// <remarks>HTML Standard §15 (rendering: §15.3 non-replaced elements, §15.3.6 sections and headings, §15.3.8 lists, §15.3.9 tables);
/// <c>q</c> draws its quotation marks through <c>::before</c> and <c>::after</c> (CSS 2.1 §12.3).</remarks>
internal static class UserAgentStyleSheet
{
    /// <summary>The sheet's text.</summary>
    public const string Text = """
        html, address, blockquote, body, center, dialog, div, figure, figcaption, footer, form, header, hr, legend, listing, main, p,
        plaintext, pre, search, xmp, article, aside, h1, h2, h3, h4, h5, h6, hgroup, nav, section, dir, dd, dl, dt, menu, ol, ul, details,
        summary, fieldset, optgroup { display: block; }
        head, link, meta, script, style, template, title, base, area, datalist, param, rp, [hidden] { display: none; }
        li { display: list-item; }
        table { display: table; }
        caption { display: table-caption; text-align: center; }
        colgroup { display: table-column-group; }
        col { display: table-column; }
        thead { display: table-header-group; }
        tbody { display: table-row-group; }
        tfoot { display: table-footer-group; }
        tr { display: table-row; }
        td, th { display: table-cell; padding: 1px; }
        th { font-weight: bold; text-align: center; }
        body { margin: 8px; }
        p, blockquote, figure, dl, pre, listing, xmp, plaintext { margin-top: 1em; margin-bottom: 1em; }
        blockquote, figure { margin-left: 40px; margin-right: 40px; }
        dd { margin-left: 40px; }
        ul, ol, menu, dir { margin-top: 1em; margin-bottom: 1em; padding-left: 40px; }
        ul ul, ol ul, ul ol, ol ol { margin-top: 0; margin-bottom: 0; }
        ul, menu, dir { list-style-type: disc; }
        ol { list-style-type: decimal; }
        ul ul, ol ul { list-style-type: circle; }
        ul ul ul, ul ol ul, ol ul ul, ol ol ul { list-style-type: square; }
        h1 { font-size: 2em; margin-top: 0.67em; margin-bottom: 0.67em; font-weight: bold; }
        h2 { font-size: 1.5em; margin-top: 0.83em; margin-bottom: 0.83em; font-weight: bold; }
        h3 { font-size: 1.17em; margin-top: 1em; margin-bottom: 1em; font-weight: bold; }
        h4 { margin-top: 1.33em; margin-bottom: 1.33em; font-weight: bold; }
        h5 { font-size: 0.83em; margin-top: 1.67em; margin-bottom: 1.67em; font-weight: bold; }
        h6 { font-size: 0.67em; margin-top: 2.33em; margin-bottom: 2.33em; font-weight: bold; }
        hr { margin-top: 0.5em; margin-bottom: 0.5em; }
        b, strong, dt { font-weight: bold; }
        i, em, cite, var, dfn, address { font-style: italic; }
        pre, code, kbd, samp, tt, listing, xmp, plaintext { font-family: monospace; }
        pre, listing, xmp, plaintext { white-space: pre; }
        sub { vertical-align: sub; font-size: smaller; }
        sup { vertical-align: super; font-size: smaller; }
        small { font-size: smaller; }
        big { font-size: larger; }
        u, ins { text-decoration: underline; }
        s, strike, del { text-decoration: line-through; }
        a:link { color: #0000ee; text-decoration: underline; }
        q::before { content: open-quote; }
        q::after { content: close-quote; }
        center { text-align: center; }
        nobr { white-space: nowrap; }
        """;
}
