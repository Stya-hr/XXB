using XXB.Core.Abstractions;
using XXB.Core.Fishing;

namespace XXB.Desktop.Session;

public enum RecognitionRegion { Ocr, Stamina, Bite, Tension, PatrolFind, GeneralFind, NewCatchDialogue }

internal static class RecognitionRegions
{
    internal static string Label(this RecognitionRegion kind) => kind switch
    {
        RecognitionRegion.Ocr => "OCR 识别",
        RecognitionRegion.Stamina => "体力",
        RecognitionRegion.Bite => "咬钩",
        RecognitionRegion.Tension => "拉线张力",
        RecognitionRegion.PatrolFind => "寻路时找鱼",
        RecognitionRegion.GeneralFind => "其他阶段找鱼",
        RecognitionRegion.NewCatchDialogue => "新鱼对话模板",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal static bool CanEditRegion(this IWorkbenchSession session, RecognitionRegion kind) =>
        kind == RecognitionRegion.Ocr
            ? !session.GetModule(ModuleId.Recognition).IsRunning
            : !session.GetModule(ModuleId.Fishing).IsRunning && !session.CalibrationRunning;

    internal static WindowRegion ReadRegion(this IWorkbenchSession session, RecognitionRegion kind) =>
        kind == RecognitionRegion.Ocr ? session.Region : session.FishingOptions.ReadRegion(kind);

    internal static WindowRegion ReadRegion(this FishingOptions options, RecognitionRegion kind) => kind switch
    {
        RecognitionRegion.Stamina => options.StaminaVision.Region,
        RecognitionRegion.Bite => options.ReelVision.BiteRegion,
        RecognitionRegion.Tension => options.ReelVision.TensionRegion,
        RecognitionRegion.NewCatchDialogue => options.ReelVision.NewCatchDialogueRegion,
        RecognitionRegion.PatrolFind => options.Find.PatrolRegion,
        RecognitionRegion.GeneralFind => options.Find.GeneralRegion,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal static FishingOptions WithRegion(this FishingOptions options, RecognitionRegion kind, WindowRegion region) => kind switch
    {
        RecognitionRegion.Stamina => options with { StaminaVision = options.StaminaVision with { Region = region } },
        RecognitionRegion.Bite => options with { ReelVision = options.ReelVision with { BiteRegion = region } },
        RecognitionRegion.Tension => options with { ReelVision = options.ReelVision with { TensionRegion = region } },
        RecognitionRegion.NewCatchDialogue => options with { ReelVision = options.ReelVision with { NewCatchDialogueRegion = region } },
        RecognitionRegion.PatrolFind => options with { Find = options.Find with { PatrolRegion = region } },
        RecognitionRegion.GeneralFind => options with { Find = options.Find with { GeneralRegion = region } },
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
