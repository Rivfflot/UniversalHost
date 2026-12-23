using Microsoft.Build.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml;

namespace UniversalHost.Build
{
    public sealed class ValidateLanguageKeys : Microsoft.Build.Utilities.Task
    {
        [Required] public ITaskItem[] Catalogs { get; set; }
        [Required] public string Accessors { get; set; }
        [Required] public ITaskItem[] Views { get; set; }

        // Avalonia 内置控件直接读取这些资源，不经过 Strings 或 L. 引用。
        private readonly Dictionary<string, string> required = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "StringTextFlyoutCutText", "Avalonia" },
            { "StringTextFlyoutCopyText", "Avalonia" },
            { "StringTextFlyoutPasteText", "Avalonia" },
            { "StringDatePickerYearText", "Avalonia" },
            { "StringDatePickerMonthText", "Avalonia" },
            { "StringDatePickerDayText", "Avalonia" }
        };

        public override bool Execute()
        {
            // 按项目现有的强类型访问器和字典初始化器格式读取键。
            var accessor = new Regex(@"\bGet\s*\(\s*nameof\s*\(\s*(\w+)\s*\)");
            ReadKeys(Accessors, accessor, (key, line) => required[key] = Accessors + ":" + line);

            var resource = new Regex(@"\{(?:Dynamic|Static)Resource\s+L\.([^\s,}]+)");
            foreach (var view in Views)
            {
                using (var xml = XmlReader.Create(view.ItemSpec))
                {
                    while (xml.Read())
                    {
                        if (xml.NodeType != XmlNodeType.Element) continue;
                        while (xml.MoveToNextAttribute())
                            foreach (Match match in resource.Matches(xml.Value))
                                required[match.Groups[1].Value] = view.ItemSpec + ":" + ((IXmlLineInfo)xml).LineNumber;
                        xml.MoveToElement();
                    }
                }
            }

            var entry = new Regex(@"^\s*\{\s*""([^""]*)""\s*,");
            foreach (var catalog in Catalogs)
            {
                var file = catalog.ItemSpec;
                var found = new HashSet<string>(StringComparer.Ordinal);
                ReadKeys(file, entry, (key, line) =>
                {
                    if (!found.Add(key))
                        Error(file, line, "LOC003", "重复的语言键 '" + key + "'。");
                    else if (!required.ContainsKey(key))
                        Error(file, line, "LOC002", "多余的语言键 '" + key + "'，请检查拼写和大小写。");
                });
                foreach (var pair in required)
                    if (!found.Contains(pair.Key))
                        Error(file, 1, "LOC001", "缺少语言键 '" + pair.Key + "'，引用位置 " + pair.Value);
            }
            return !Log.HasLoggedErrors;
        }

        private static void ReadKeys(string file, Regex pattern, Action<string, int> accept)
        {
            int line = 0;
            foreach (var text in File.ReadLines(file))
            {
                line++;
                if (text.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                foreach (Match match in pattern.Matches(text))
                    accept(match.Groups[1].Value, line);
            }
        }

        private void Error(string file, int line, string code, string message)
        {
            Log.LogError(null, code, null, Path.GetFullPath(file), line, 1, 0, 0, message);
        }
    }
}
