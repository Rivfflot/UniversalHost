using System;
using System.Collections.Generic;

namespace UniversalHost.Localization;

public sealed record Documentation(
    string Title,
    IReadOnlyList<DocumentationBlock> Blocks,
    IReadOnlyList<DocumentationHeading> Headings);

public sealed record DocumentationBlock(
    IReadOnlyList<DocumentationInline> Inlines,
    int HeadingLevel = 0,
    string? ListMarker = null,
    IReadOnlyList<IReadOnlyList<DocumentationCell>>? TableRows = null);

public sealed record DocumentationInline(string Text, bool IsCode = false, bool IsBold = false);

public sealed record DocumentationCell(IReadOnlyList<DocumentationInline> Inlines);

public sealed record DocumentationHeading(int BlockIndex, string Title, int Level);

public enum DocumentationTopic { UserGuide, Shortcuts }

public static class DocumentationService
{
    public static Documentation Get(DocumentationTopic topic)
    {
        bool chinese = LanguageCatalog.Language == "zh-CN";
        return CompiledDocumentation.Get(topic switch
        {
            DocumentationTopic.Shortcuts => chinese ? "快捷键" : "Shortcuts",
            DocumentationTopic.UserGuide => chinese ? "使用说明" : "UserGuide",
            _ => throw new ArgumentOutOfRangeException(nameof(topic))
        });
    }
}
