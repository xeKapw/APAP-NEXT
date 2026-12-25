using Apap.Core;
using Apap.Games.AzurPromilia;
using Apap.Plugins.AutoMinigame;

namespace Apap.Desktop;

// 自动小游戏的注册、参数校验与活动创建独立成一个 partial，避免 Workbench.cs 继续膨胀。
internal sealed partial class Workbench
{
    private static readonly PluginSpec MinigameSpec = AutoMinigameTask.Spec;

    private static bool MinigameFieldsAllowed(Job job) =>
        job.Plugin == MinigameSpec.Id || job.Minigames == null && job.MinigameSeconds == 300 && job.InputDelayMs == 50;

    private static bool MinigameAccepts(Job job) => AutoMinigameTask.Accepts(job);

    private static IActivity MinigameActivity(GameSession session, Job job) => new AutoMinigameTask(session, job);
}
