using System.Text;
using SwitchingTicket.Core.Domain;

namespace SwitchingTicket.Core.Engine;

/// <summary>把 <see cref="OperationTicket"/> 渲染为可打印的中文操作票文本。</summary>
public static class TicketTextRenderer
{
    private const int TotalWidth = 104;
    private const int ContentWidth = 92; // 序号前缀占 5 列，勾选框占 3 列

    public static string Render(OperationTicket ticket)
    {
        var sb = new StringBuilder();
        var rule = new string('=', TotalWidth);
        var thin = new string('-', TotalWidth);

        sb.AppendLine(rule);
        sb.AppendLine(Center("倒 闸 操 作 票", TotalWidth));
        sb.AppendLine(rule);
        sb.AppendLine($"票号：{ticket.Id}");
        sb.AppendLine($"变电站：{ticket.StationName}");
        sb.AppendLine($"操作任务：{ticket.Task}");
        if (!string.IsNullOrWhiteSpace(ticket.CommandNo))
            sb.AppendLine($"调度命令号：{ticket.CommandNo}");
        sb.AppendLine($"生成时间：{ticket.GeneratedAt:yyyy-MM-dd HH:mm:ss}    检查策略：{PolicyDisplay(ticket.PolicyName)}");
        sb.AppendLine(thin);
        sb.AppendLine("序号   操作项目".PadRight(TotalWidth));
        sb.AppendLine(thin);

        foreach (var step in ticket.Steps)
        {
            var prefix = $"{step.Order,3}  ";
            var first = Wrap(step.Title, ContentWidth);
            var lines = first.Split('\n');
            sb.Append(prefix).Append(lines[0]);
            sb.Append("   □"); // 执行勾选框
            sb.AppendLine();
            for (var i = 1; i < lines.Length; i++)
                sb.Append(new string(' ', prefix.Length)).AppendLine(lines[i]);
            if (!string.IsNullOrWhiteSpace(step.Detail))
            {
                foreach (var dl in Wrap("（设备明细）" + step.Detail, ContentWidth - 4).Split('\n'))
                    sb.Append(new string(' ', prefix.Length + 2)).AppendLine(dl);
            }
        }

        sb.AppendLine(thin);
        var s = ticket.Stats;
        sb.AppendLine($"统计：共 {s.TotalSteps} 步；一次设备操作 {s.DeviceOperationSteps} 步、" +
                      $"熔断器操作 {s.FuseSteps} 步、检查 {s.CheckSteps} 步、验电 {s.VoltageTestSteps} 步、" +
                      $"准备/汇报 {s.PrepareOrNoticeSteps} 步；涉及设备 {s.DistinctOperatedDevices} 台。");
        if (s.SeparateTicketsTotalSteps is { } separate)
        {
            sb.AppendLine($"步数优化：分别开票合计 {separate} 步 → 合并票 {s.TotalSteps} 步，" +
                          $"减少 {s.SavedSteps} 步（防误顺序与验电闸门不变）。");
        }
        sb.AppendLine(ticket.IsValid
            ? "规则校验：通过（回放全部步骤，未发现违序/漏验电/带接地合闸等问题）。"
            : $"规则校验：发现 {ticket.Errors.Count()} 个错误、{ticket.Warnings.Count()} 个警告。");

        foreach (var issue in ticket.Issues)
        {
            sb.AppendLine($"  [{issue.Severity}] {issue.Code}" +
                          (issue.StepOrder is { } o ? $"（第{o}步）" : "") + $"：{issue.Message}");
        }
        foreach (var note in ticket.Notes)
            sb.AppendLine($"说明：{note}");

        sb.AppendLine(rule);
        sb.AppendLine("操作人：__________   监护人：__________   值班负责人：__________   时间：____年__月__日 __时__分");
        return sb.ToString();
    }

    private static string PolicyDisplay(string name) => name switch
    {
        "PerDevice" => "标准（逐设备位置检查，贴近手写票）",
        "AggregateGates" => "紧凑（多间隔分层汇总检查，步数优先）",
        _ => name
    };

    private static string Center(string text, int width)
    {
        var w = DisplayWidth(text);
        var left = Math.Max(0, (width - w) / 2);
        return new string(' ', left) + text;
    }

    /// <summary>
    /// 按显示宽度（中日韩字符按 2 列）换行；连续 ASCII 串（编号、英文）作为整体不拆断，
    /// 超长 ASCII 串才硬切。
    /// </summary>
    public static string Wrap(string text, int maxWidth)
    {
        var result = new StringBuilder();
        var lineWidth = 0;
        var i = 0;
        while (i < text.Length)
        {
            var ch = text[i];
            if (ch == '\n')
            {
                result.Append(ch);
                lineWidth = 0;
                i++;
                continue;
            }

            // 连续 ASCII 非空白字符视为一个 token（如 1002、RD1）。
            if (ch < 0x80 && !char.IsWhiteSpace(ch))
            {
                var j = i;
                var token = new StringBuilder();
                while (j < text.Length && text[j] < 0x80 && !char.IsWhiteSpace(text[j]))
                {
                    token.Append(text[j]);
                    j++;
                }
                foreach (var c in token.ToString())
                {
                    if (lineWidth + 1 > maxWidth)
                    {
                        result.Append('\n');
                        lineWidth = 0;
                    }
                    result.Append(c);
                    lineWidth++;
                }
                i = j;
                continue;
            }

            var cw = IsWide(ch) ? 2 : 1;
            if (lineWidth + cw > maxWidth)
            {
                result.Append('\n');
                lineWidth = 0;
            }
            result.Append(ch);
            lineWidth += cw;
            i++;
        }
        return result.ToString();
    }

    private static int DisplayWidth(string text)
    {
        var w = 0;
        foreach (var ch in text) w += IsWide(ch) ? 2 : 1;
        return w;
    }

    private static bool IsWide(char ch)
    {
        var c = (int)ch;
        return c >= 0x1100 && (
            c <= 0x115F ||
            c is >= 0x2E80 and <= 0xA4CF ||
            c is >= 0xAC00 and <= 0xD7A3 ||
            c is >= 0xF900 and <= 0xFAFF ||
            c is >= 0xFE30 and <= 0xFE4F ||
            c is >= 0xFF00 and <= 0xFF60 ||
            c is >= 0xFFE0 and <= 0xFFE6 ||
            c is >= 0x20000 and <= 0x3FFFD);
    }
}
