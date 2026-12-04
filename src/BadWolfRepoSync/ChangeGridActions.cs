using System.Windows.Input;
using BadWolfRepoSync.Core;

namespace BadWolfRepoSync;

internal static class ChangeGridActions
{
    internal static bool Handle(ChangeRow row, Key key, bool isRepeat, Action openDiff)
    {
        if (key == Key.Space)
        {
            if (!isRepeat && row.CanApply) row.IsSelected = !row.IsSelected;
            return true;
        }
        if (key == Key.Enter)
        {
            if (!isRepeat) openDiff();
            return true;
        }
        return false;
    }
}
