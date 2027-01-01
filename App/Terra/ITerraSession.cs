using System.Text.Json;

namespace Nrtk;

internal enum TerraProvider { CodexCli, ChatGptPlan }

internal interface ITerraSession : IDisposable
{
    Task Start(CancellationToken token);
    Task<string> Decide(TerraSessionTurn turn, CancellationToken token);
}

internal sealed record TerraSessionConfiguration(string Actor, string Side, string Effort,
    string Instructions, IReadOnlyList<TerraTool> Tools);

internal sealed record TerraSessionTurn(string Text, JsonElement Schema,
    Func<string, JsonElement, Task<object>> Tool);
