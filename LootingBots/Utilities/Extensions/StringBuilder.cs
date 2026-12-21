using System.Text;
using UnityEngine;

namespace LootingBots.Utilities.Extensions;

public static class StringBuilderExtensions
{
    public static void AppendLabeledData(
        this StringBuilder builder,
        string label,
        string data,
        Color labelColor,
        Color dataColor,
        bool labelEnabled = true
    )
    {
        if (labelEnabled)
        {
            builder.Append($"<color={labelColor.GetRichTextColor()}>{label}:</color>");
        }
        builder.Append($"<color={dataColor.GetRichTextColor()}>{data}</color>\n");
    }

    public static void AppendLine(this StringBuilder builder, string text, Color color)
    {
        builder.Append($"<color={color.GetRichTextColor()}>{text}</color>\n");
    }
}
