using PerfilCerto.Core;
using Xunit;

namespace PerfilCerto.Tests;

public class UpdaterNetworkTests
{
    [Fact]
    public void NoInternetIsExplainedAndRetried()
    {
        var ex = new System.Net.Http.HttpRequestException("Este host não é conhecido.",
            new System.Net.Sockets.SocketException(11001));
        Assert.True(Updater.IsNetwork(ex));
        Assert.StartsWith("Sem conexão com a internet", Updater.Explain(ex));
        var notFound = new System.Net.Http.HttpRequestException("404", null, System.Net.HttpStatusCode.NotFound);
        Assert.False(Updater.IsNetwork(notFound));
    }
}
