namespace Apap.Windows;

internal static class ChildDialogRule
{
    internal static bool Title(string title) => title is "kmenureg.exe - Application Error"
        or "kmenureg.exe - 应用程序错误" or "kmenureg.exe - 應用程式錯誤";
    internal static bool Accept(int buttons, bool ok, bool code) => buttons == 1 && ok && code;
}
