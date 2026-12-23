using Apap.Core;

namespace Apap.Games.AzurPromilia;

public enum RegionStep { Register, Confirmed, Wait, Open, Pick, PickAbove, Review }

// One decision state per positioning attempt. Only Positioning can issue input.
public delegate RegionStep RegionDecision(IEnumerable<string> hits, long nowMs, bool registrationFailed);

public sealed record ChestLabels(bool Prompt, bool Essence, TextHit[] Amounts);
public delegate ValueTask<ChestLabels> ReadChestLabels(Frame frame, ReadText read, bool hasPrompt, CancellationToken token);
