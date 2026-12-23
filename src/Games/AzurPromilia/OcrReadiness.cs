namespace Apap.Games.AzurPromilia;

public sealed record OcrReadiness(string Locale, string Engine, bool Windows, bool Model, bool Installing, bool Restart = false)
{
    public bool Blocked => Locale == "ja-JP" ? !Model : !Windows && !(Locale == "zh-CN" && Engine == "onnx" && Model);
}
