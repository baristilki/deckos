using System.Reflection;
using System.Security.Principal;
using PcCompanion.Core.Messaging;

namespace PcCompanion.Server;

public sealed class ServerInfo
{
    public ServerInfo()
    {
        var informational = typeof(ServerInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

        // .NET SDK sürüme "+<commit>" ekler; istemciye sade sürüm gitsin.
        var plus = informational.IndexOf('+');
        Version = plus >= 0 ? informational[..plus] : informational;

        using var identity = WindowsIdentity.GetCurrent();
        Elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public string Name => "PcCompanion";

    public string Version { get; }

    public string Machine => Environment.MachineName;

    /// <summary>Yönetici yetkisi yoksa bazı sensörler (CPU sıcaklığı, fan) eksik gelir.</summary>
    public bool Elevated { get; }

    public ServerIdentity ToIdentity() => new(Name, Version, Machine, Elevated);
}
