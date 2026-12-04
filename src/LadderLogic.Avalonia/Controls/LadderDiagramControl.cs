using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using LadderLogic.Core.Ast;

namespace LadderLogic.Avalonia.Controls;

/// <summary>
/// Native Avalonia control that renders an IEC 61131-3 <see cref="LadderProgram"/>
/// with left/right power rails, live energized power-flow coloring, parallel OR branches,
/// contacts, function blocks (TON/TOF/TP/CTU/CMP), and output coils.
/// </summary>
public sealed class LadderDiagramControl : Control
{
    public static readonly StyledProperty<LadderProgram?> ProgramProperty =
        AvaloniaProperty.Register<LadderDiagramControl, LadderProgram?>(nameof(Program));

    public LadderProgram? Program
    {
        get => GetValue(ProgramProperty);
        set => SetValue(ProgramProperty, value);
    }

    private static readonly Pen RailPen = new(Brushes.DeepSkyBlue, 3);
    private static readonly Pen WireInactivePen = new(new SolidColorBrush(Color.Parse("#475569")), 2);
    private static readonly Pen WireActivePen = new(new SolidColorBrush(Color.Parse("#22C55E")), 3);
    private static readonly IBrush CardBg = new SolidColorBrush(Color.Parse("#1E293B"));
    private static readonly IBrush TextBrush = new SolidColorBrush(Color.Parse("#F1F5F9"));
    private static readonly IBrush MutedBrush = new SolidColorBrush(Color.Parse("#94A3B8"));
    private static readonly Typeface MonoFont = new("Consolas, Courier New, monospace");

    static LadderDiagramControl()
    {
        AffectsRender<LadderDiagramControl>(ProgramProperty);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(new SolidColorBrush(Color.Parse("#0B1120")), new Rect(Bounds.Size));

        var program = Program;
        if (program is null || program.Rungs.Count == 0)
            return;

        double leftRailX = 28;
        double rightRailX = Math.Max(640, Bounds.Width - 28);
        double y = 32;

        // Precompute total height dynamically based on branch depth per rung
        double totalHeight = 24;
        foreach (var rung in program.Rungs)
            totalHeight += MeasureRungHeight(rung);
        totalHeight = Math.Max(Bounds.Height - 24, totalHeight);

        // Vertical power rails
        context.DrawLine(RailPen, new Point(leftRailX, 16), new Point(leftRailX, totalHeight));
        context.DrawLine(WireInactivePen, new Point(rightRailX, 16), new Point(rightRailX, totalHeight));

        foreach (var rung in program.Rungs)
        {
            DrawText(context, $"Network {rung.NetworkNumber}: {rung.Title}", leftRailX + 12, y - 18, 12, MutedBrush);

            double x = leftRailX;
            double rungY = y + 36;
            bool lastPower = true;

            foreach (var node in rung.Nodes)
            {
                if (node is LadderCoilNode coil)
                {
                    double coilX = Math.Max(x + 24, rightRailX - 110);
                    context.DrawLine(WirePen(coil.HasPowerIn), new Point(x, rungY), new Point(coilX, rungY));
                    DrawCoil(context, coil, coilX, rungY);
                    context.DrawLine(WirePen(coil.HasPowerOut), new Point(coilX + 80, rungY), new Point(Math.Max(rightRailX, coilX + 96), rungY));
                    x = rightRailX;
                    lastPower = coil.HasPowerOut;
                }
                else
                {
                    double nextX = DrawNode(context, node, x, rungY);
                    x = nextX;
                    lastPower = node.HasPowerOut;
                }
            }

            if (x < rightRailX)
                context.DrawLine(WirePen(lastPower), new Point(x, rungY), new Point(rightRailX, rungY));

            y += MeasureRungHeight(rung);
        }
    }

    private static double MeasureNodeWidth(LadderNode node) => node switch
    {
        LadderContactNode => 110,
        LadderFunctionBlockNode => 144,
        LadderParallelBranchNode p => MeasureParallelWidth(p),
        LadderCoilNode => 80,
        _ => 40
    };

    private static double MeasureParallelWidth(LadderParallelBranchNode parallel)
    {
        double maxBranchWidth = 110;
        foreach (var branch in parallel.Branches)
        {
            double w = 0;
            foreach (var n in branch.Nodes)
                w += MeasureNodeWidth(n);
            if (w > maxBranchWidth) maxBranchWidth = w;
        }
        return maxBranchWidth + 32;
    }

    private static double MeasureRungHeight(LadderRung rung)
    {
        int maxBranches = 1;
        foreach (var node in rung.Nodes)
        {
            if (node is LadderParallelBranchNode p && p.Branches.Count > maxBranches)
                maxBranches = p.Branches.Count;
        }
        return 82 + (maxBranches * 48);
    }

    private double DrawNode(DrawingContext ctx, LadderNode node, double x, double y)
    {
        switch (node)
        {
            case LadderContactNode contact:
                return DrawContact(ctx, contact, x, y);
            case LadderFunctionBlockNode fb:
                return DrawFunctionBlock(ctx, fb, x, y);
            case LadderParallelBranchNode parallel:
                return DrawParallel(ctx, parallel, x, y);
            default:
                return x + 40;
        }
    }

    private double DrawContact(DrawingContext ctx, LadderContactNode c, double x, double y)
    {
        const double width = 110;
        double mid = x + width / 2;
        ctx.DrawLine(WirePen(c.HasPowerIn), new Point(x, y), new Point(mid - 14, y));
        ctx.DrawLine(WirePen(c.HasPowerOut), new Point(mid + 14, y), new Point(x + width, y));

        var symPen = WirePen(c.IsClosed && c.HasPowerIn);
        ctx.DrawLine(symPen, new Point(mid - 14, y - 12), new Point(mid - 14, y + 12));
        ctx.DrawLine(symPen, new Point(mid + 14, y - 12), new Point(mid + 14, y + 12));

        if (c.ContactType == ContactType.NC)
            ctx.DrawLine(symPen, new Point(mid - 10, y + 10), new Point(mid + 10, y - 10));
        else if (c.ContactType == ContactType.Rising)
            DrawText(ctx, "P", mid - 4, y - 8, 12, TextBrush);
        else if (c.ContactType == ContactType.Falling)
            DrawText(ctx, "N", mid - 4, y - 8, 12, TextBrush);

        DrawText(ctx, c.TagName, x + 12, y - 28, 11, TextBrush);
        return x + width;
    }

    private double DrawParallel(DrawingContext ctx, LadderParallelBranchNode parallel, double x, double y)
    {
        double branchWidth = MeasureParallelWidth(parallel);
        const double rowHeight = 48;
        double endX = x + branchWidth;

        for (int i = 0; i < parallel.Branches.Count; i++)
        {
            double by = y + i * rowHeight;
            var branch = parallel.Branches[i];
            if (i > 0)
            {
                ctx.DrawLine(WirePen(parallel.HasPowerIn), new Point(x + 12, y), new Point(x + 12, by));
                ctx.DrawLine(WirePen(branch.HasPowerOut), new Point(endX - 12, y), new Point(endX - 12, by));
            }

            double bx = x + 12;
            foreach (var n in branch.Nodes)
                bx = DrawNode(ctx, n, bx, by);
            if (bx < endX - 12)
                ctx.DrawLine(WirePen(branch.HasPowerOut), new Point(bx, by), new Point(endX - 12, by));
        }

        ctx.DrawLine(WirePen(parallel.HasPowerIn), new Point(x, y), new Point(x + 12, y));
        ctx.DrawLine(WirePen(parallel.HasPowerOut), new Point(endX - 12, y), new Point(endX, y));
        return endX;
    }

    private double DrawFunctionBlock(DrawingContext ctx, LadderFunctionBlockNode fb, double x, double y)
    {
        const double boxW = 112;
        const double boxH = 54;
        ctx.DrawLine(WirePen(fb.HasPowerIn), new Point(x, y), new Point(x + 16, y));

        var rect = new Rect(x + 16, y - boxH / 2, boxW, boxH);
        ctx.DrawRectangle(CardBg, WirePen(fb.HasPowerOut), rect, 6, 6);
        DrawText(ctx, $"{fb.BlockType} ({fb.InstanceName})", rect.X + 8, rect.Y + 6, 11, TextBrush);

        string liveLine = fb.BlockType is FunctionBlockType.TON or FunctionBlockType.TOF or FunctionBlockType.TP
            ? $"ET: {fb.ElapsedSeconds:F1}s"
            : fb.BlockType is FunctionBlockType.CTU or FunctionBlockType.CTD
                ? $"CV: {fb.CurrentCount}"
                : $"OP: {fb.Operator}";
        DrawText(ctx, liveLine, rect.X + 8, rect.Y + 26, 11, MutedBrush);

        ctx.DrawLine(WirePen(fb.HasPowerOut), new Point(rect.Right, y), new Point(rect.Right + 16, y));
        return rect.Right + 16;
    }

    private static void DrawCoil(DrawingContext ctx, LadderCoilNode coil, double x, double y)
    {
        var pen = WirePen(coil.IsEnergized);
        ctx.DrawLine(WirePen(coil.HasPowerIn), new Point(x, y), new Point(x + 22, y));
        ctx.DrawEllipse(coil.IsEnergized ? new SolidColorBrush(Color.Parse("#14532D")) : CardBg, pen, new Point(x + 40, y), 18, 16);

        string symbol = coil.CoilType switch
        {
            CoilType.Set => "S",
            CoilType.Reset => "R",
            CoilType.Inverted => "/",
            _ => " "
        };
        if (symbol != " ")
            DrawText(ctx, symbol, x + 36, y - 8, 13, TextBrush);

        ctx.DrawLine(pen, new Point(x + 58, y), new Point(x + 80, y));
        DrawText(ctx, coil.TagName, x + 8, y - 34, 11, TextBrush);
    }

    private static Pen WirePen(bool active) => active ? WireActivePen : WireInactivePen;

    private static void DrawText(DrawingContext ctx, string text, double x, double y, double size, IBrush brush)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, MonoFont, size, brush);
        ctx.DrawText(ft, new Point(x, y));
    }
}
