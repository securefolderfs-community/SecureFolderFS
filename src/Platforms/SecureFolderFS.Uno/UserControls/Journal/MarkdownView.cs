using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Markdig;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI.Text;

namespace SecureFolderFS.Uno.UserControls.Journal
{
    /// <summary>
    /// Displays Markdown as formatted text.
    /// </summary>
    /// <remarks>
    /// Markdig parses the text, and every element is rendered to plain text controls, which draw the same on
    /// WinUI and Uno Skia. Images are loaded through <see cref="ImageResolver"/>, and only ever from relative
    /// links - a remote image is never fetched, so previewing an entry cannot make a network request.
    /// </remarks>
    public sealed partial class MarkdownView : ContentControl
    {
        private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
            .UseEmphasisExtras()
            .UseTaskLists()
            .UseAutoLinks()
            .Build();

        private static readonly FontFamily CodeFontFamily = new(OperatingSystem.IsWindows() ? "Consolas" : "Menlo");

        private Func<string, Task<ImageSource?>>? _imageResolver;

        public MarkdownView()
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            IsTabStop = false;
        }

        public string? Markdown
        {
            get => (string?)GetValue(MarkdownProperty);
            set => SetValue(MarkdownProperty, value);
        }
        public static readonly DependencyProperty MarkdownProperty =
            DependencyProperty.Register(nameof(Markdown), typeof(string), typeof(MarkdownView), new PropertyMetadata(null, (s, _) => ((MarkdownView)s).Render()));

        /// <summary>
        /// Gets or sets the brush that accents quotes and links.
        /// </summary>
        public Brush? AccentBrush
        {
            get => (Brush?)GetValue(AccentBrushProperty);
            set => SetValue(AccentBrushProperty, value);
        }
        public static readonly DependencyProperty AccentBrushProperty =
            DependencyProperty.Register(nameof(AccentBrush), typeof(Brush), typeof(MarkdownView), new PropertyMetadata(null, (s, _) => ((MarkdownView)s).Render()));

        /// <summary>
        /// Gets or sets the brush behind code and of dividers.
        /// </summary>
        public Brush? SubtleBrush
        {
            get => (Brush?)GetValue(SubtleBrushProperty);
            set => SetValue(SubtleBrushProperty, value);
        }
        public static readonly DependencyProperty SubtleBrushProperty =
            DependencyProperty.Register(nameof(SubtleBrush), typeof(Brush), typeof(MarkdownView), new PropertyMetadata(null, (s, _) => ((MarkdownView)s).Render()));

        /// <summary>
        /// Gets or sets the function that loads the image a relative link points to. Without one, images are
        /// shown as their description.
        /// </summary>
        public Func<string, Task<ImageSource?>>? ImageResolver
        {
            get => _imageResolver;
            set
            {
                _imageResolver = value;
                Render();
            }
        }

        private void Render()
        {
            var panel = new StackPanel { Spacing = FontSize * 0.75d };
            if (!string.IsNullOrEmpty(Markdown))
            {
                foreach (var block in Markdig.Markdown.Parse(Markdown, Pipeline))
                {
                    if (RenderBlock(block) is { } element)
                        panel.Children.Add(element);
                }
            }

            Content = panel;
        }

        private FrameworkElement? RenderBlock(Markdig.Syntax.Block block)
        {
            switch (block)
            {
                case HeadingBlock heading:
                {
                    // Relative to the body, so the whole page scales with its font size
                    var scale = heading.Level switch { 1 => 1.6d, 2 => 1.35d, 3 => 1.15d, _ => 1d };
                    var textBlock = CreateTextBlock(heading.Inline, FontSize * scale);
                    textBlock.FontWeight = FontWeights.SemiBold;
                    textBlock.Margin = new(0d, FontSize * 0.5d, 0d, 0d);

                    return textBlock;
                }

                // Text cannot hold an image, so a paragraph of images alone is laid out as a column of them
                case ParagraphBlock { Inline: { } inlines } when IsImageParagraph(inlines):
                {
                    var images = new StackPanel { Spacing = FontSize * 0.5d };
                    foreach (var image in inlines.OfType<LinkInline>())
                        images.Children.Add(CreateImage(image));

                    return images;
                }

                case ParagraphBlock paragraph:
                    return CreateTextBlock(paragraph.Inline, FontSize);

                case QuoteBlock quote:
                {
                    var content = new StackPanel { Spacing = FontSize * 0.5d, Opacity = 0.8d };
                    foreach (var child in quote)
                    {
                        if (RenderBlock(child) is not { } element)
                            continue;

                        if (element is TextBlock textBlock)
                            textBlock.FontStyle = FontStyle.Italic;

                        content.Children.Add(element);
                    }

                    return new Border
                    {
                        BorderBrush = AccentBrush,
                        BorderThickness = new(3d, 0d, 0d, 0d),
                        Padding = new(FontSize, 0d, 0d, 0d),
                        Child = content
                    };
                }

                case ListBlock list:
                    return RenderList(list);

                case FencedCodeBlock or CodeBlock:
                {
                    var code = ((LeafBlock)block).Lines.ToString().TrimEnd('\n', '\r');
                    return new Border
                    {
                        Background = SubtleBrush,
                        CornerRadius = new(6d),
                        Padding = new(FontSize * 0.75d),
                        Child = new TextBlock
                        {
                            Text = code,
                            FontFamily = CodeFontFamily,
                            FontSize = FontSize * 0.85d,
                            TextWrapping = TextWrapping.Wrap,
                            IsTextSelectionEnabled = true
                        }
                    };
                }

                case ThematicBreakBlock:
                    return new Border
                    {
                        Height = 1d,
                        Margin = new(FontSize * 3d, FontSize * 0.5d, FontSize * 3d, FontSize * 0.5d),
                        Background = SubtleBrush
                    };

                // Raw HTML is shown as written rather than interpreted
                case HtmlBlock html:
                    return new TextBlock { Text = html.Lines.ToString(), FontSize = FontSize, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };

                default:
                    return null;
            }
        }

        private FrameworkElement RenderList(ListBlock list)
        {
            var panel = new StackPanel { Spacing = FontSize * 0.35d };
            var number = int.TryParse(list.OrderedStart, NumberStyles.Integer, CultureInfo.InvariantCulture, out var start) ? start : 1;

            foreach (var item in list)
            {
                if (item is not ListItemBlock listItem)
                    continue;

                var grid = new Grid { ColumnSpacing = FontSize * 0.5d };
                grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new() { Width = new(1d, GridUnitType.Star) });

                var content = new StackPanel { Spacing = FontSize * 0.35d };
                foreach (var child in listItem)
                {
                    if (RenderBlock(child) is { } element)
                        content.Children.Add(element);
                }

                var marker = GetTaskState(listItem) is { } isChecked
                    ? (FrameworkElement)new CheckBox { IsChecked = isChecked, IsHitTestVisible = false, IsTabStop = false, MinWidth = 0d, Padding = new(0d), VerticalAlignment = VerticalAlignment.Top }
                    : new TextBlock { Text = list.IsOrdered ? $"{number}." : "•", FontSize = FontSize, Opacity = 0.7d };

                Grid.SetColumn(content, 1);
                grid.Children.Add(marker);
                grid.Children.Add(content);
                panel.Children.Add(grid);
                number++;
            }

            return panel;
        }

        private TextBlock CreateTextBlock(ContainerInline? inlines, double fontSize)
        {
            var textBlock = new TextBlock
            {
                FontSize = fontSize,
                LineHeight = fontSize * 1.55d,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            };

            if (inlines is not null)
            {
                foreach (var inline in inlines)
                    AppendInline(textBlock.Inlines, inline);
            }

            return textBlock;
        }

        private void AppendInline(InlineCollection target, Markdig.Syntax.Inlines.Inline inline)
        {
            switch (inline)
            {
                case LiteralInline literal:
                {
                    // The space that separates a task box from its text is replaced by the checkbox itself
                    var text = literal.Content.ToString();
                    target.Add(new Run { Text = literal.PreviousSibling is TaskList ? text.TrimStart() : text });
                    break;
                }

                // Rendered by the list, as a checkbox in place of the bullet
                case TaskList:
                    break;

                case EmphasisInline emphasis:
                {
                    var span = new Span();
                    if (emphasis.DelimiterChar == '~')
                        span.TextDecorations = TextDecorations.Strikethrough;
                    else if (emphasis.DelimiterCount >= 2)
                        span.FontWeight = FontWeights.Bold;
                    else
                        span.FontStyle = FontStyle.Italic;

                    foreach (var child in emphasis)
                        AppendInline(span.Inlines, child);

                    target.Add(span);
                    break;
                }

                case CodeInline code:
                    target.Add(new Run { Text = code.Content, FontFamily = CodeFontFamily });
                    break;

                case LinkInline { IsImage: true } image:
                {
                    // Never fetched - a remote image would be a request leaving the vault's machine
                    var description = new Span { FontStyle = FontStyle.Italic };
                    foreach (var child in image)
                        AppendInline(description.Inlines, child);

                    target.Add(description);
                    break;
                }

                case LinkInline link:
                {
                    var hyperlink = CreateHyperlink(link.Url);
                    if (hyperlink is null)
                    {
                        foreach (var child in link)
                            AppendInline(target, child);

                        break;
                    }

                    foreach (var child in link)
                        AppendInline(hyperlink.Inlines, child);

                    target.Add(hyperlink);
                    break;
                }

                case AutolinkInline autolink:
                {
                    var url = autolink.IsEmail ? $"mailto:{autolink.Url}" : autolink.Url;
                    if (CreateHyperlink(url) is { } hyperlink)
                    {
                        hyperlink.Inlines.Add(new Run { Text = autolink.Url });
                        target.Add(hyperlink);
                    }
                    else
                        target.Add(new Run { Text = autolink.Url });

                    break;
                }

                case LineBreakInline lineBreak:
                    target.Add(lineBreak.IsHard ? new LineBreak() : new Run { Text = " " });
                    break;

                case HtmlEntityInline entity:
                    target.Add(new Run { Text = entity.Transcoded.ToString() });
                    break;

                case HtmlInline html:
                    target.Add(new Run { Text = html.Tag });
                    break;

                case ContainerInline container:
                {
                    foreach (var child in container)
                        AppendInline(target, child);

                    break;
                }
            }
        }

        private FrameworkElement CreateImage(LinkInline image)
        {
            var description = GetPlainText(image);
            var host = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock
                {
                    Text = description.Length > 0 ? description : image.Url,
                    FontSize = FontSize * 0.9d,
                    FontStyle = FontStyle.Italic,
                    Opacity = 0.6d,
                    TextWrapping = TextWrapping.Wrap
                }
            };

            // Anything that is not a relative link - a web address included - keeps showing its description
            if (_imageResolver is { } resolver && image.Url is { Length: > 0 } url && !url.Contains(':') && !url.StartsWith("//", StringComparison.Ordinal))
                _ = LoadImageAsync(host, resolver, url, description);

            return host;
        }

        private static async Task LoadImageAsync(Border host, Func<string, Task<ImageSource?>> resolver, string url, string description)
        {
            try
            {
                if (await resolver(url) is not { } source)
                    return;

                var image = new Image { Source = source, Stretch = Stretch.None };
                AutomationProperties.SetName(image, description);
                ToolTipService.SetToolTip(image, description.Length > 0 ? description : null);

                // Large images shrink to the width of the page, while small ones keep their size
                host.Child = new Viewbox
                {
                    Child = image,
                    Stretch = Stretch.Uniform,
                    StretchDirection = StretchDirection.DownOnly,
                    MaxHeight = 560d
                };
            }
            catch (Exception ex)
            {
                // The description stays in place of an image that cannot be loaded
                _ = ex;
            }
        }

        private static bool IsImageParagraph(ContainerInline inlines)
        {
            var hasImage = false;
            foreach (var inline in inlines)
            {
                switch (inline)
                {
                    case LinkInline { IsImage: true }:
                        hasImage = true;
                        break;

                    case LineBreakInline:
                    case LiteralInline literal when literal.Content.IsEmptyOrWhitespace():
                        break;

                    default:
                        return false;
                }
            }

            return hasImage;
        }

        private static string GetPlainText(ContainerInline container)
        {
            var builder = new StringBuilder();
            foreach (var inline in container)
            {
                switch (inline)
                {
                    case LiteralInline literal:
                        builder.Append(literal.Content.ToString());
                        break;

                    case ContainerInline child:
                        builder.Append(GetPlainText(child));
                        break;
                }
            }

            return builder.ToString().Trim();
        }

        private Hyperlink? CreateHyperlink(string? url)
        {
            // Only addresses meant for a browser or mail client are opened - anything else stays plain text
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "mailto"))
                return null;

            return new Hyperlink { NavigateUri = uri, Foreground = AccentBrush };
        }

        private static bool? GetTaskState(ListItemBlock listItem)
        {
            if (listItem.Count == 0 || listItem[0] is not ParagraphBlock { Inline.FirstChild: TaskList task })
                return null;

            return task.Checked;
        }
    }
}
