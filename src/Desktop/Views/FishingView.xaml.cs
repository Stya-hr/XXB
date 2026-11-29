using System.Windows;
using System.Windows.Controls;
using XXB.Desktop.Session;
using XXB.Desktop.ViewModels;

namespace XXB.Desktop.Views;

public partial class FishingView : ResourceDictionary
{
    private void RefreshModelChoices(object sender, EventArgs e)
    {
        if (sender is not ComboBox { DataContext: WorkbenchViewModel workbench } combo)
            return;

        var kind = combo.Name switch
        {
            "FishModel" => YoloModelKind.Fish,
            "LineModel" => YoloModelKind.WhiteLine,
            "CoastModel" => YoloModelKind.Coastline,
            _ => throw new InvalidOperationException("Unknown YOLO model picker.")
        };
        workbench.RefreshModels(kind);
    }
}
