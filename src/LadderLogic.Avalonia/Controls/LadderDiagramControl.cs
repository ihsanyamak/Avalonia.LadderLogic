using System;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using LadderLogic.Core.Ast;

namespace LadderLogic.Avalonia.Controls;

/// <summary>
/// Native Avalonia control that renders an IEC 61131-3 <see cref="LadderProgram"/>
/// with left/right power rails, live power-flow coloring, parallel OR branches,
/// contacts, function blocks (TON/TOF/TP/CTU/CTD/CMP/Math), and output coils.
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

    private const double BranchRowHeight = 68;
    private static readonly IBrush CanvasBg = new SolidColorBrush(Color.Parse("#0B1120"));
    private static readonly Pen RailPen = new(Brushes.DeepSkyBlue, 3);
    private static readonly Pen WireInactivePen = new(new SolidColorBrush(Color.Parse("#475569")), 2);
    private static readonly Pen WireActivePen = new(new SolidColorBrush(Color.Parse("#22C55E")), 3);
    private static readonly IBrush CardBg = new SolidColorBrush(Color.Parse("#1E293B"));
    private static readonly IBrush EnergizedCoilFill = new SolidColorBrush(Color.Parse("#14532D"));
    private static readonly IBrush TextBrush = new SolidColorBrush(Color.Parse("#F1F5F9"));
    private static readonly IBrush MutedBrush = new SolidColorBrush(Color.Parse("#94A3B8"));
    private static readonly Typeface MonoFont = new("Consolas, Courier New, monospace");

    static LadderDiagramControl()
    {
        AffectsMeasure<LadderDiagramControl>(ProgramProperty);
        AffectsRender<LadderDiagramControl>(ProgramProperty);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var program = Program;
        if (program is null || program.Rungs.Count == 0)
            return new Size(640, 240);

        double maxWidth = 680;
        double totalHeight = 40;
        foreach (var rung in program.Rungs)
        {
            double rungW = 96 + MeasureRungWidth(rung);
            if (rungW > maxWidth) maxWidth = rungW;
            totalHeight += MeasureRungHeight(rung);
        }

        double w = double.IsFinite(availableSize.Width) ? Math.Max(maxWidth, availableSize.Width) : maxWidth;
        double h = double.IsFinite(availableSize.Height) ? Math.Max(totalHeight, availableSize.Height) : totalHeight;
        return new Size(w, h);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(CanvasBg, new Rect(Bounds.Size));

        var program = Program;
        if (program is null || program.Rungs.Count == 0)
            return;

        double leftRailX = 28;
        double maxContentWidth = program.Rungs.Max(MeasureRungWidth);
        double rightRailX = Math.Max(Math.Max(640, Bounds.Width - 28), leftRailX + maxContentWidth + 44);
        double y = 32;

        double totalHeight = 24;
        foreach (var rung in program.Rungs)
            totalHeight += MeasureRungHeight(rung);
        totalHeight = Math.Max(Bounds.Height - 24, totalHeight);

        context.DrawLine(RailPen, new Point(leftRailX, 16), new Point(leftRailX, totalHeight));
        context.DrawLine(WireInactivePen, new Point(rightRailX, 16), new Point(rightRailX, totalHeight));

        foreach (var rung in program.Rungs)
        {
            DrawText(context, $"Network {rung.NetworkNumber}: {rung.Title}", leftRailX + 12, y - 18, 12, MutedBrush);

            double x = leftRailX;
            double rungY = y + 36;
            bool lastPower = true;

            for (int idx = 0; idx < rung.Nodes.Count; idx++)
            {
                var node = rung.Nodes[idx];
                bool isFinalNode = idx == rung.Nodes.Count - 1;

                if (node is LadderCoilNode coil && isFinalNode)
                {
                    double coilX = Math.Max(x + 24, rightRailX - 104);
                    context.DrawLine(WirePen(coil.HasPowerIn), new Point(x, rungY), new Point(coilX, rungY));
                    double afterCoilX = DrawCoil(context, coil, coilX, rungY);
                    context.DrawLine(WireInactivePen, new Point(afterCoilX, rungY), new Point(rightRailX, rungY));
                    x = rightRailX;
                    lastPower = false;
                }
                else
                {
                    x = DrawNode(context, node, x, rungY);
                    lastPower = node.HasPowerOut;
                }
            }

            if (x < rightRailX)
                context.DrawLine(WirePen(lastPower), new Point(x, rungY), new Point(rightRailX, rungY));

            y += MeasureRungHeight(rung);
        }
    }

    private static double MeasureRungWidth(LadderRung rung)
    {
        double w = 0;
        foreach (var n in rung.Nodes)
            w += MeasureNodeWidth(n);
        return w;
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

    private static double MeasureNodeHeight(LadderNode node) => node switch
    {
        LadderParallelBranchNode p => MeasureParallelHeight(p),
        _ => BranchRowHeight
    };

    private static double MeasureParallelHeight(LadderParallelBranchNode parallel)
    {
        if (parallel.Branches.Count == 0) return BranchRowHeight;
        double sum = 0;
        foreach (var b in parallel.Branches)
            sum += MeasureBranchHeight(b);
        return sum;
    }

    private static double MeasureBranchHeight(LadderBranch branch)
    {
        double maxH = BranchRowHeight;
        foreach (var n in branch.Nodes)
        {
            double h = MeasureNodeHeight(n);
            if (h > maxH) maxH = h;
        }
        return maxH;
    }

    private static double MeasureRungHeight(LadderRung rung)
    {
        double maxContentH = BranchRowHeight;
        foreach (var node in rung.Nodes)
        {
            double h = MeasureNodeHeight(node);
            if (h > maxContentH) maxContentH = h;
        }
        return 56 + maxContentH;
    }

    private double DrawNode(DrawingContext ctx, LadderNode node, double x, double y) => node switch
    {
        LadderContactNode contact => DrawContact(ctx, contact, x, y),
        LadderFunctionBlockNode fb => DrawFunctionBlock(ctx, fb, x, y),
        LadderParallelBranchNode parallel => DrawParallel(ctx, parallel, x, y),
        LadderCoilNode coil => DrawCoil(ctx, coil, x, y),
        _ => x + 40
    };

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
        double endX = x + branchWidth;
        double currentY = y;
        double prevY = y;

        for (int i = 0; i < parallel.Branches.Count; i++)
        {
            var branch = parallel.Branches[i];
            if (i > 0)
            {
                // Draw vertical rail segments incrementally per branch row so lower inactive branches never overwrite upper active green rails
                ctx.DrawLine(WirePen(parallel.HasPowerIn), new Point(x + 12, prevY), new Point(x + 12, currentY));
                bool rightSegmentActive = parallel.Branches.Skip(i).Any(b => b.HasPowerOut);
                ctx.DrawLine(WirePen(rightSegmentActive), new Point(endX - 12, prevY), new Point(endX - 12, currentY));
            }

            double bx = x + 12;
            foreach (var n in branch.Nodes)
                bx = DrawNode(ctx, n, bx, currentY);
            if (bx < endX - 12)
                ctx.DrawLine(WirePen(branch.HasPowerOut), new Point(bx, currentY), new Point(endX - 12, currentY));

            prevY = currentY;
            currentY += MeasureBranchHeight(branch);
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

        string label = string.IsNullOrWhiteSpace(fb.InstanceName)
            ? fb.BlockType.ToString()
            : $"{fb.BlockType} ({fb.InstanceName})";
        DrawText(ctx, label, rect.X + 8, rect.Y + 6, 11, TextBrush);

        string liveLine = fb.BlockType switch
        {
            FunctionBlockType.TON or FunctionBlockType.TOF or FunctionBlockType.TP => $"ET: {fb.ElapsedSeconds:F1}s",
            FunctionBlockType.CTU or FunctionBlockType.CTD => $"CV: {fb.CurrentCount}",
            FunctionBlockType.CMP => $"OP: {fb.Operator}",
            _ => $"OUT: {fb.EvaluatedNumericResult:0.##}"
        };
        DrawText(ctx, liveLine, rect.X + 8, rect.Y + 26, 11, MutedBrush);

        ctx.DrawLine(WirePen(fb.HasPowerOut), new Point(rect.Right, y), new Point(rect.Right + 16, y));
        return rect.Right + 16;
    }

    private static double DrawCoil(DrawingContext ctx, LadderCoilNode coil, double x, double y)
    {
        var pen = WirePen(coil.IsEnergized);
        ctx.DrawLine(WirePen(coil.HasPowerIn), new Point(x, y), new Point(x + 22, y));
        ctx.DrawEllipse(coil.IsEnergized ? EnergizedCoilFill : CardBg, pen, new Point(x + 40, y), 18, 16);

        string symbol = coil.CoilType switch
        {
            CoilType.Set => "S",
            CoilType.Reset => "R",
            CoilType.Inverted => "/",
            _ => " "
        };
        if (symbol != " ")
            DrawText(ctx, symbol, x + 36, y - 8, 13, TextBrush);

        ctx.DrawLine(WireInactivePen, new Point(x + 58, y), new Point(x + 80, y));
        DrawText(ctx, coil.TagName, x + 8, y - 34, 11, TextBrush);
        return x + 80;
    }

    private static Pen WirePen(bool active) => active ? WireActivePen : WireInactivePen;

    private static void DrawText(DrawingContext ctx, string text, double x, double y, double size, IBrush brush)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, MonoFont, size, brush);
        ctx.DrawText(ft, new Point(x, y));
    }
}
