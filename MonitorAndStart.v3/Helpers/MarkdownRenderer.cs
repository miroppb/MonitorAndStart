using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;

namespace MonitorAndStart.v3.Helpers
{
    /// <summary>
    /// Small dependency-free Markdown renderer for job descriptions. It produces a
    /// FlowDocument so the hosting FlowDocumentScrollViewer supplies the scrollbar.
    /// Supports headings, bold, italic, inline code, fenced code blocks, bullet and
    /// ordered lists, blockquotes, horizontal rules and links.
    /// </summary>
    internal static class MarkdownRenderer
    {
        private static readonly Brush TextBrush = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD));
        private static readonly Brush MutedBrush = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF));
        private static readonly Brush CodeBrush = new SolidColorBrush(Color.FromRgb(0x23, 0x23, 0x25));
        private static readonly FontFamily UiFont = new FontFamily("Segoe UI");
        private static readonly FontFamily MonoFont = new FontFamily("Consolas");

        private static readonly Regex InlinePattern = new Regex(
            @"(?<code>`[^`\n]+`)|(?<bold>\*\*[^*\n]+\*\*)|(?<italic>\*[^*\n]+\*)|(?<link>\[(?<linkText>[^\]\n]+)\]\((?<linkUrl>[^)\n]+)\))",
            RegexOptions.Compiled);
        private static readonly Regex HeadingPattern = new Regex(@"^(#{1,6})\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex BulletPattern = new Regex(@"^[-*+]\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex OrderedPattern = new Regex(@"^\d+\.\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex RulePattern = new Regex(@"^(-{3,}|\*{3,}|_{3,})$", RegexOptions.Compiled);

        public static FlowDocument Render(string? markdown)
        {
            var doc = new FlowDocument
            {
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = TextBrush,
                PagePadding = new Thickness(0, 0, 8, 0),
                TextAlignment = TextAlignment.Left
            };

            if (string.IsNullOrWhiteSpace(markdown))
                return doc;

            var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            int i = 0;
            while (i < lines.Length)
            {
                string line = lines[i].Trim();

                if (line.Length == 0) { i++; continue; }

                if (line.StartsWith("```", StringComparison.Ordinal))
                {
                    var code = new List<string>();
                    i++;
                    while (i < lines.Length && !lines[i].Trim().StartsWith("```", StringComparison.Ordinal))
                    {
                        code.Add(lines[i]);
                        i++;
                    }
                    if (i < lines.Length) i++; // closing fence

                    var codePara = new Paragraph
                    {
                        Background = CodeBrush,
                        FontFamily = MonoFont,
                        FontSize = 11,
                        Foreground = TextBrush,
                        Padding = new Thickness(8),
                        Margin = new Thickness(0, 4, 0, 8)
                    };
                    codePara.Inlines.Add(new Run(string.Join("\n", code)));
                    doc.Blocks.Add(codePara);
                    continue;
                }

                if (RulePattern.IsMatch(line))
                {
                    doc.Blocks.Add(new Paragraph
                    {
                        BorderBrush = MutedBrush,
                        BorderThickness = new Thickness(0, 1, 0, 0),
                        Margin = new Thickness(0, 6, 0, 6)
                    });
                    i++;
                    continue;
                }

                var heading = HeadingPattern.Match(line);
                if (heading.Success)
                {
                    int level = heading.Groups[1].Value.Length;
                    var para = new Paragraph
                    {
                        FontSize = Math.Max(12, 19 - level * 2),
                        FontWeight = FontWeights.SemiBold,
                        Foreground = Brushes.White,
                        Margin = new Thickness(0, level == 1 ? 8 : 6, 0, 4)
                    };
                    AddInlines(para.Inlines, heading.Groups[2].Value);
                    doc.Blocks.Add(para);
                    i++;
                    continue;
                }

                if (line.StartsWith(">", StringComparison.Ordinal))
                {
                    var para = new Paragraph { Foreground = MutedBrush, Margin = new Thickness(12, 4, 0, 4) };
                    AddInlines(para.Inlines, line.TrimStart('>').Trim());
                    doc.Blocks.Add(para);
                    i++;
                    continue;
                }

                if (BulletPattern.IsMatch(line) || OrderedPattern.IsMatch(line))
                {
                    bool ordered = OrderedPattern.IsMatch(line);
                    var list = new List
                    {
                        MarkerStyle = ordered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                        Margin = new Thickness(12, 4, 0, 8)
                    };
                    while (i < lines.Length)
                    {
                        string itemLine = lines[i].Trim();
                        var bullet = BulletPattern.Match(itemLine);
                        var numbered = OrderedPattern.Match(itemLine);
                        string? content = bullet.Success ? bullet.Groups[1].Value
                            : numbered.Success ? numbered.Groups[1].Value
                            : null;
                        if (content is null) break;

                        var itemPara = new Paragraph { Margin = new Thickness(0, 1, 0, 1) };
                        AddInlines(itemPara.Inlines, content);
                        list.ListItems.Add(new ListItem(itemPara));
                        i++;
                    }
                    doc.Blocks.Add(list);
                    continue;
                }

                var paragraphLines = new List<string>();
                while (i < lines.Length && IsPlainLine(lines[i]))
                {
                    paragraphLines.Add(lines[i].Trim());
                    i++;
                }
                if (paragraphLines.Count > 0)
                {
                    var para = new Paragraph { Margin = new Thickness(0, 2, 0, 6) };
                    AddInlines(para.Inlines, string.Join(" ", paragraphLines));
                    doc.Blocks.Add(para);
                }
            }

            return doc;
        }

        private static bool IsPlainLine(string line)
        {
            string s = line.Trim();
            return s.Length > 0
                && !s.StartsWith("```", StringComparison.Ordinal)
                && !s.StartsWith(">", StringComparison.Ordinal)
                && !HeadingPattern.IsMatch(s)
                && !BulletPattern.IsMatch(s)
                && !OrderedPattern.IsMatch(s)
                && !RulePattern.IsMatch(s);
        }

        private static void AddInlines(InlineCollection inlines, string text)
        {
            int pos = 0;
            foreach (Match match in InlinePattern.Matches(text))
            {
                if (match.Index > pos)
                    inlines.Add(new Run(text.Substring(pos, match.Index - pos)));

                if (match.Groups["code"].Success)
                {
                    inlines.Add(new Run(TrimDelimiters(match.Groups["code"].Value, '`'))
                    {
                        FontFamily = MonoFont,
                        Background = CodeBrush
                    });
                }
                else if (match.Groups["bold"].Success)
                {
                    inlines.Add(new Bold(new Run(TrimDelimiters(match.Groups["bold"].Value, '*'))));
                }
                else if (match.Groups["italic"].Success)
                {
                    inlines.Add(new Italic(new Run(TrimDelimiters(match.Groups["italic"].Value, '*'))));
                }
                else if (match.Groups["link"].Success)
                {
                    var hyperlink = new Hyperlink(new Run(match.Groups["linkText"].Value))
                    {
                        NavigateUri = new Uri(match.Groups["linkUrl"].Value, UriKind.RelativeOrAbsolute)
                    };
                    hyperlink.RequestNavigate += (_, args) => OpenLink(args.Uri);
                    inlines.Add(hyperlink);
                }

                pos = match.Index + match.Length;
            }

            if (pos < text.Length)
                inlines.Add(new Run(text.Substring(pos)));
        }

        private static string TrimDelimiters(string value, char marker)
            => value.Length >= 2 && value[0] == marker && value[value.Length - 1] == marker
                ? value.Substring(1, value.Length - 2)
                : value;

        private static void OpenLink(Uri uri)
        {
            try
            {
                Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
            }
            catch
            {
                // Ignore unavailable browsers or invalid targets.
            }
        }
    }
}
