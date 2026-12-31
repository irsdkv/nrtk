using System.Text.Json;

namespace Nrtk;

internal interface ITerraSession : IDisposable
{
    Task Start(CancellationToken token);
    Task<string> Decide(string text, JsonElement schema);
}
