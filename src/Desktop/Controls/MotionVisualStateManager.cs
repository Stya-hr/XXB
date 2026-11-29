using System.Windows;

namespace XXB.Desktop.Controls;

public sealed class MotionVisualStateManager : VisualStateManager
{
    protected override bool GoToStateCore(FrameworkElement control, FrameworkElement stateGroupsRoot,
        string stateName, VisualStateGroup group, VisualState state, bool useTransitions)
    {
        return group is not null && state is not null && base.GoToStateCore(control, stateGroupsRoot, stateName, group, state,
            useTransitions && group.CurrentState is not null && control.IsEnabled && SystemParameters.ClientAreaAnimation);
    }
}
