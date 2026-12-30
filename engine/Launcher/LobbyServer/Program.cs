using System.Net;
using System.Net.Sockets;
using Sandbox.Network;

var port = PeerProtocol.ServerPort;
var relayRate = 1024;
for ( var i = 0; i + 1 < args.Length; i += 2 )
{
	if ( args[i] == "--port" ) port = int.Parse( args[i + 1] );
	else if ( args[i] == "--relay-rate" ) relayRate = int.Parse( args[i + 1] );
	else
	{
		Console.WriteLine( "sbox-lobby-server [--port 27119] [--relay-rate 1024]\n\nThe relay rate is how many KB each player can have passed on in a second, when their router doesn't let others through." );
		return 1;
	}
}

using var server = new LobbyServer( port, relayRate * 1024 );
Console.WriteLine( $"Lobby server on UDP port {port}" );
server.Run();
return 0;
