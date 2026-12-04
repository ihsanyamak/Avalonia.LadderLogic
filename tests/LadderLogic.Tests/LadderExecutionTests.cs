using System;
using LadderLogic.Core.Ast;
using LadderLogic.Core.Execution;
using Xunit;

namespace LadderLogic.Tests;

public sealed class LadderExecutionTests
{
    private sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public void Advance(TimeSpan delta) => _now += delta;
        public override DateTimeOffset GetUtcNow() => _now;
    }

    [Fact]
    public void SealInLatch_StartStopParallelBranch_LatchesAndUnlatchesDeterministically()
    {
        var program = new LadderProgram
        {
            Rungs =
            [
                new LadderRung
                {
                    Nodes =
                    [
                        new LadderParallelBranchNode
                        {
                            Branches =
                            [
                                new LadderBranch { Nodes = [new LadderContactNode { ContactType = ContactType.NO, TagName = "Start" }] },
                                new LadderBranch { Nodes = [new LadderContactNode { ContactType = ContactType.NO, TagName = "Motor" }] }
                            ]
                        },
                        new LadderContactNode { ContactType = ContactType.NC, TagName = "Stop" },
                        new LadderCoilNode { CoilType = CoilType.Normal, TagName = "Motor" }
                    ]
                }
            ]
        };

        var engine = new LadderExecutionEngine();
        var ctx = new LadderExecutionContext();

        // Press Start -> Motor ON
        ctx.SetValue("Start", true);
        engine.ExecuteScanCycle(program, ctx);
        Assert.True(ctx.GetBool("Motor"));

        // Release Start -> Motor stays ON via seal-in branch
        ctx.SetValue("Start", false);
        engine.ExecuteScanCycle(program, ctx);
        Assert.True(ctx.GetBool("Motor"));

        // Press Stop -> Motor OFF
        ctx.SetValue("Stop", true);
        engine.ExecuteScanCycle(program, ctx);
        Assert.False(ctx.GetBool("Motor"));
    }

    [Fact]
    public void RisingAndFallingEdgeContacts_FireForExactlyOneScanCycle()
    {
        var program = new LadderProgram
        {
            Rungs =
            [
                new LadderRung
                {
                    Nodes =
                    [
                        new LadderContactNode { Id = "c-rise", ContactType = ContactType.Rising, TagName = "Btn" },
                        new LadderCoilNode { CoilType = CoilType.Normal, TagName = "RiseOut" }
                    ]
                },
                new LadderRung
                {
                    Nodes =
                    [
                        new LadderContactNode { Id = "c-fall", ContactType = ContactType.Falling, TagName = "Btn" },
                        new LadderCoilNode { CoilType = CoilType.Normal, TagName = "FallOut" }
                    ]
                }
            ]
        };

        var engine = new LadderExecutionEngine();
        var ctx = new LadderExecutionContext();

        ctx.SetValue("Btn", true);
        engine.ExecuteScanCycle(program, ctx);
        Assert.True(ctx.GetBool("RiseOut"));
        Assert.False(ctx.GetBool("FallOut"));

        // Second scan while still true -> rising edge must be false
        engine.ExecuteScanCycle(program, ctx);
        Assert.False(ctx.GetBool("RiseOut"));

        // Drop to false -> falling edge fires once
        ctx.SetValue("Btn", false);
        engine.ExecuteScanCycle(program, ctx);
        Assert.True(ctx.GetBool("FallOut"));

        engine.ExecuteScanCycle(program, ctx);
        Assert.False(ctx.GetBool("FallOut"));
    }

    [Fact]
    public void TonTimer_EnergizesOutputAfterPresetTimeAndResetsOnDrop()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var engine = new LadderExecutionEngine(clock);
        var ctx = new LadderExecutionContext();

        var program = new LadderProgram
        {
            Rungs =
            [
                new LadderRung
                {
                    Nodes =
                    [
                        new LadderContactNode { ContactType = ContactType.NO, TagName = "In" },
                        new LadderFunctionBlockNode
                        {
                            BlockType = FunctionBlockType.TON,
                            InstanceName = "T1",
                            Pins = [new LadderPin { Name = "PT", LiteralValue = 3.0 }]
                        },
                        new LadderCoilNode { CoilType = CoilType.Normal, TagName = "Done" }
                    ]
                }
            ]
        };

        ctx.SetValue("In", true);
        engine.ExecuteScanCycle(program, ctx);
        Assert.False(ctx.GetBool("Done"));

        clock.Advance(TimeSpan.FromSeconds(2.0));
        engine.ExecuteScanCycle(program, ctx);
        Assert.False(ctx.GetBool("Done"));

        clock.Advance(TimeSpan.FromSeconds(1.1));
        engine.ExecuteScanCycle(program, ctx);
        Assert.True(ctx.GetBool("Done"));

        ctx.SetValue("In", false);
        engine.ExecuteScanCycle(program, ctx);
        Assert.False(ctx.GetBool("Done"));
    }

    [Fact]
    public void TofAndTpTimers_FollowIecTimingSemantics()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var engine = new LadderExecutionEngine(clock);
        var ctx = new LadderExecutionContext();

        var program = new LadderProgram
        {
            Rungs =
            [
                new LadderRung
                {
                    Nodes =
                    [
                        new LadderContactNode { ContactType = ContactType.NO, TagName = "Trig" },
                        new LadderFunctionBlockNode
                        {
                            BlockType = FunctionBlockType.TOF,
                            InstanceName = "T_Off",
                            Pins = [new LadderPin { Name = "PT", LiteralValue = 2.0 }]
                        },
                        new LadderCoilNode { CoilType = CoilType.Normal, TagName = "TofQ" }
                    ]
                },
                new LadderRung
                {
                    Nodes =
                    [
                        new LadderContactNode { ContactType = ContactType.NO, TagName = "PulseIn" },
                        new LadderFunctionBlockNode
                        {
                            BlockType = FunctionBlockType.TP,
                            InstanceName = "T_Pulse",
                            Pins = [new LadderPin { Name = "PT", LiteralValue = 1.5 }]
                        },
                        new LadderCoilNode { CoilType = CoilType.Normal, TagName = "TpQ" }
                    ]
                }
            ]
        };

        // TOF stays ON for 2s after Trig drops
        ctx.SetValue("Trig", true);
        ctx.SetValue("PulseIn", true);
        engine.ExecuteScanCycle(program, ctx);
        Assert.True(ctx.GetBool("TofQ"));
        Assert.True(ctx.GetBool("TpQ"));

        ctx.SetValue("Trig", false);
        ctx.SetValue("PulseIn", false);
        engine.ExecuteScanCycle(program, ctx);
        Assert.True(ctx.GetBool("TofQ"));
        Assert.True(ctx.GetBool("TpQ"));

        clock.Advance(TimeSpan.FromSeconds(1.6));
        engine.ExecuteScanCycle(program, ctx);
        Assert.True(ctx.GetBool("TofQ"));   // 1.6s < 2.0s
        Assert.False(ctx.GetBool("TpQ"));   // 1.6s >= 1.5s pulse finished

        clock.Advance(TimeSpan.FromSeconds(0.5));
        engine.ExecuteScanCycle(program, ctx);
        Assert.False(ctx.GetBool("TofQ"));  // 2.1s >= 2.0s
    }

    [Fact]
    public void CtuCounterAndComparatorAndMath_WorkTogetherAndSerializeRoundTrip()
    {
        var program = new LadderProgram
        {
            Title = "Counter & Compare Test",
            Rungs =
            [
                new LadderRung
                {
                    Nodes =
                    [
                        new LadderContactNode { ContactType = ContactType.NO, TagName = "Pulse" },
                        new LadderFunctionBlockNode
                        {
                            BlockType = FunctionBlockType.CTU,
                            InstanceName = "C1",
                            Pins =
                            [
                                new LadderPin { Name = "PV", LiteralValue = 3 },
                                new LadderPin { Name = "R", TagName = "Reset" },
                                new LadderPin { Name = "CV", TagName = "Count" }
                            ]
                        },
                        new LadderCoilNode { CoilType = CoilType.Set, TagName = "BatchDone" }
                    ]
                },
                new LadderRung
                {
                    Nodes =
                    [
                        new LadderFunctionBlockNode
                        {
                            BlockType = FunctionBlockType.CMP,
                            InstanceName = "CMP1",
                            Operator = ">=",
                            Pins =
                            [
                                new LadderPin { Name = "IN1", TagName = "Temp" },
                                new LadderPin { Name = "IN2", LiteralValue = 80.0 }
                            ]
                        },
                        new LadderCoilNode { CoilType = CoilType.Normal, TagName = "OverTemp" }
                    ]
                }
            ]
        };

        // Verify polymorphic AST JSON serialization round-trip
        var json = program.ToJson();
        var reloaded = LadderProgram.FromJson(json);
        Assert.NotNull(reloaded);
        Assert.Equal(2, reloaded!.Rungs.Count);

        var engine = new LadderExecutionEngine();
        var ctx = new LadderExecutionContext();
        ctx.SetValue("Temp", 85.2);

        for (int i = 0; i < 3; i++)
        {
            ctx.SetValue("Pulse", true);
            engine.ExecuteScanCycle(reloaded, ctx);
            ctx.SetValue("Pulse", false);
            engine.ExecuteScanCycle(reloaded, ctx);
        }

        Assert.Equal(3.0, ctx.GetDouble("Count"));
        Assert.True(ctx.GetBool("BatchDone"));
        Assert.True(ctx.GetBool("OverTemp"));
    }

    [Fact]
    public void CtdCounter_LoadsPresetViaLdPinAndCountsDownToZero()
    {
        var program = new LadderProgram
        {
            Rungs =
            [
                new LadderRung
                {
                    Nodes =
                    [
                        new LadderContactNode { ContactType = ContactType.NO, TagName = "DownPulse" },
                        new LadderFunctionBlockNode
                        {
                            BlockType = FunctionBlockType.CTD,
                            InstanceName = "C_Down",
                            Pins =
                            [
                                new LadderPin { Name = "PV", LiteralValue = 2 },
                                new LadderPin { Name = "LD", TagName = "Load" },
                                new LadderPin { Name = "CV", TagName = "Remaining" }
                            ]
                        },
                        new LadderCoilNode { CoilType = CoilType.Normal, TagName = "Empty" }
                    ]
                }
            ]
        };

        var engine = new LadderExecutionEngine();
        var ctx = new LadderExecutionContext();

        // Load PV=2 via LD pin
        ctx.SetValue("Load", true);
        engine.ExecuteScanCycle(program, ctx);
        Assert.Equal(2.0, ctx.GetDouble("Remaining"));
        Assert.False(ctx.GetBool("Empty"));

        ctx.SetValue("Load", false);
        for (int i = 0; i < 2; i++)
        {
            ctx.SetValue("DownPulse", true);
            engine.ExecuteScanCycle(program, ctx);
            ctx.SetValue("DownPulse", false);
            engine.ExecuteScanCycle(program, ctx);
        }

        Assert.Equal(0.0, ctx.GetDouble("Remaining"));
        Assert.True(ctx.GetBool("Empty"));
    }

    [Fact]
    public void UnnamedFunctionBlocks_DoNotCollideInTimerOrCounterState()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var engine = new LadderExecutionEngine(clock);
        var ctx = new LadderExecutionContext();

        var program = new LadderProgram
        {
            Rungs =
            [
                new LadderRung
                {
                    Nodes =
                    [
                        new LadderContactNode { ContactType = ContactType.NO, TagName = "In1" },
                        new LadderFunctionBlockNode { BlockType = FunctionBlockType.TON, Pins = [new LadderPin { Name = "PT", LiteralValue = 2.0 }] },
                        new LadderCoilNode { CoilType = CoilType.Normal, TagName = "Out1" }
                    ]
                },
                new LadderRung
                {
                    Nodes =
                    [
                        new LadderContactNode { ContactType = ContactType.NO, TagName = "In2" },
                        new LadderFunctionBlockNode { BlockType = FunctionBlockType.TON, Pins = [new LadderPin { Name = "PT", LiteralValue = 2.0 }] },
                        new LadderCoilNode { CoilType = CoilType.Normal, TagName = "Out2" }
                    ]
                }
            ]
        };

        ctx.SetValue("In1", true);
        ctx.SetValue("In2", false);
        engine.ExecuteScanCycle(program, ctx);
        clock.Advance(TimeSpan.FromSeconds(2.5));
        engine.ExecuteScanCycle(program, ctx);

        Assert.True(ctx.GetBool("Out1"));
        Assert.False(ctx.GetBool("Out2"));
    }

    [Fact]
    public void FromJson_PreservesInitialMemoryValuesAndCaseInsensitivity()
    {
        var original = new LadderProgram
        {
            InitialMemory = { ["StartEnable"] = true, ["Gain"] = 4.5 },
            Rungs =
            [
                new LadderRung
                {
                    Nodes =
                    [
                        new LadderContactNode { ContactType = ContactType.NO, TagName = "startenable" },
                        new LadderFunctionBlockNode
                        {
                            BlockType = FunctionBlockType.MUL,
                            Pins =
                            [
                                new LadderPin { Name = "IN1", TagName = "gain" },
                                new LadderPin { Name = "IN2", LiteralValue = 2.0 },
                                new LadderPin { Name = "OUT", TagName = "Result" }
                            ]
                        },
                        new LadderCoilNode { CoilType = CoilType.Normal, TagName = "MathOk" }
                    ]
                }
            ]
        };

        var reloaded = LadderProgram.FromJson(original.ToJson())!;
        var engine = new LadderExecutionEngine();
        var ctx = new LadderExecutionContext();
        engine.ExecuteScanCycle(reloaded, ctx);

        Assert.True(ctx.GetBool("MathOk"));
        Assert.Equal(9.0, ctx.GetDouble("Result"), precision: 4);
    }

    [Fact]
    public void TpTimer_ResetsElapsedTimeImmediatelyWhenPulseFinishesWithInputFalse_AndCoilWrittenFiresOnlyOnChange()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var engine = new LadderExecutionEngine(clock);
        var ctx = new LadderExecutionContext();
        int coilWriteEvents = 0;
        ctx.CoilWritten = (_, _) => coilWriteEvents++;

        var tp = new LadderFunctionBlockNode
        {
            BlockType = FunctionBlockType.TP,
            InstanceName = "TP_OneShot",
            Pins = [new LadderPin { Name = "PT", LiteralValue = 1.0 }, new LadderPin { Name = "ET", TagName = "TpEt" }]
        };
        var program = new LadderProgram
        {
            Rungs =
            [
                new LadderRung
                {
                    Nodes =
                    [
                        new LadderContactNode { ContactType = ContactType.NO, TagName = "Trig" },
                        tp,
                        new LadderCoilNode { CoilType = CoilType.Normal, TagName = "PulseOut" }
                    ]
                }
            ]
        };

        ctx.SetValue("Trig", true);
        engine.ExecuteScanCycle(program, ctx);
        Assert.True(ctx.GetBool("PulseOut"));
        Assert.Equal(1, coilWriteEvents);

        ctx.SetValue("Trig", false);
        engine.ExecuteScanCycle(program, ctx);
        Assert.Equal(1, coilWriteEvents); // Unchanged TRUE -> no duplicate event

        clock.Advance(TimeSpan.FromSeconds(1.1));
        engine.ExecuteScanCycle(program, ctx);
        Assert.False(ctx.GetBool("PulseOut"));
        Assert.Equal(0.0, ctx.GetDouble("TpEt"), precision: 5); // Immediate ET reset per IEC 61131-3
        Assert.Equal(2, coilWriteEvents);
    }
}
