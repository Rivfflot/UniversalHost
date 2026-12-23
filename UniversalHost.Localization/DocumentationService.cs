using System;

namespace UniversalHost.Localization;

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
