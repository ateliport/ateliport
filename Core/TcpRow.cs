namespace RemoteLauncher.Core;

/// <summary>A TCP connection of this PC that is open now.</summary>
public sealed record TcpRow(int LocalPort, string RemoteAddress);
