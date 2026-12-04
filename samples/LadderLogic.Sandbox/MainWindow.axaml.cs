using System;
using Avalonia.Controls;
using Avalonia.Threading;
using LadderLogic.Core.Ast;
using LadderLogic.Core.Execution;

namespace LadderLogic.Sandbox;

public partial class MainWindow : Window
{
    private readonly LadderProgram _program;
    private readonly LadderExecutionEngine _engine = new();
    private readonly LadderExecutionContext _context = new();
    private readonly DispatcherTimer _scanTimer;

    public MainWindow()
    {
        InitializeComponent();
        _program = CreateSampleProgram();
        Diagram.Program = _program;

        _scanTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _scanTimer.Tick += (_, _) => RunScan();
        _scanTimer.Start();
    }

    private void RunScan()
    {
        _context.SetValue("I0.0_Start", BtnStart.IsChecked == true);
        _context.SetValue("I0.1_Stop", BtnStop.IsChecked == true);
        _context.SetValue("I0.2_Sensor", BtnSensor.IsChecked == true);
        _context.SetValue("I0.3_Reset", BtnReset.IsChecked == true);

        _engine.ExecuteScanCycle(_program, _context);
        Diagram.InvalidateVisual();

        TxtLiveState.Text =
            $"Motor={(_context.GetBool("Q0.0_Motor") ? "ON" : "OFF")} | Ready={(_context.GetBool("Q0.1_Ready") ? "ON" : "OFF")} | BatchFull={(_context.GetBool("Q0.2_BatchFull") ? "ON" : "OFF")} | Count={_context.GetDouble("MW10_Count"):0}";
    }

    private static LadderProgram CreateSampleProgram() => new()
    {
        Title = "Motor Seal-In + TON Delay + CTU Counter",
        Rungs =
        [
            new LadderRung
            {
                NetworkNumber = 1,
                Title = "Motor Start/Stop Seal-In Latch",
                Nodes =
                [
                    new LadderParallelBranchNode
                    {
                        Branches =
                        [
                            new LadderBranch { Nodes = [new LadderContactNode { ContactType = ContactType.NO, TagName = "I0.0_Start" }] },
                            new LadderBranch { Nodes = [new LadderContactNode { ContactType = ContactType.NO, TagName = "Q0.0_Motor" }] }
                        ]
                    },
                    new LadderContactNode { ContactType = ContactType.NC, TagName = "I0.1_Stop" },
                    new LadderCoilNode { CoilType = CoilType.Normal, TagName = "Q0.0_Motor" }
                ]
            },
            new LadderRung
            {
                NetworkNumber = 2,
                Title = "2.5s Run-Up Ready Timer (TON)",
                Nodes =
                [
                    new LadderContactNode { ContactType = ContactType.NO, TagName = "Q0.0_Motor" },
                    new LadderFunctionBlockNode
                    {
                        BlockType = FunctionBlockType.TON,
                        InstanceName = "T1",
                        Pins = [new LadderPin { Name = "PT", LiteralValue = 2.5 }]
                    },
                    new LadderCoilNode { CoilType = CoilType.Normal, TagName = "Q0.1_Ready" }
                ]
            },
            new LadderRung
            {
                NetworkNumber = 3,
                Title = "Part Counter (CTU PV=5)",
                Nodes =
                [
                    new LadderContactNode { ContactType = ContactType.NO, TagName = "I0.2_Sensor" },
                    new LadderFunctionBlockNode
                    {
                        BlockType = FunctionBlockType.CTU,
                        InstanceName = "C1",
                        Pins =
                        [
                            new LadderPin { Name = "PV", LiteralValue = 5 },
                            new LadderPin { Name = "R", TagName = "I0.3_Reset" },
                            new LadderPin { Name = "CV", TagName = "MW10_Count" }
                        ]
                    },
                    new LadderCoilNode { CoilType = CoilType.Normal, TagName = "Q0.2_BatchFull" }
                ]
            }
        ]
    };
}
