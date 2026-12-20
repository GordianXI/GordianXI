// src/Gordian.Core/Network/Lobby/LobbyRequestException.cs
using System;

namespace Gordian.Core.Network.Lobby
{
    /// <summary>
    /// The lobby error codes LandSandBoat sends in S2C 0x04 ResponseError. The client shows them with 3000 added
    /// ("FFXI-3305"). Codes referenced from LandSandBoat (https://github.com/LandSandBoat/server,
    /// src/login/login_errors.h) and XiPackets (https://github.com/atom0s/XiPackets, lobby/Protocol.md).
    /// </summary>
    public static class LobbyErrorCode
    {
        public const int CharacterAlreadyLoggedIn = 201;
        public const int WorldIsFull = 208;
        /// <summary>
        /// FFXI-3301: a communication error between the lobby and the FFXI server; the client tells the player to log out of
        /// PlayOnline and wait a few minutes (XiPackets lobby/Protocol.md). Spec v2.1.22: the lobby could not match 0x26's AuthCode to a live PlayOnline session; not a wrong password.
        /// </summary>
        public const int CommunicationError = 301;
        /// <summary>FFXI-3300: the protocol is not supported (spec v2.1.22 section 4.5.10).</summary>
        public const int ProtocolNotSupported = 300;
        /// <summary>FFXI-3302: authentication failed, wrong password (spec v2.1.22 section 4.5.10).</summary>
        public const int PasswordIncorrect = 302;
        public const int UnableToConnectToWorldServer = 305;
        public const int CharacterNameUnavailable = 313;
        public const int FailedToRegisterWithNameServer = 314;
        public const int CharacterParametersIncorrect = 321;
        public const int GameDataUpdated = 331;
        public const int CouldNotConnectToLobbyServer = 332;

        /// <summary>The number the client shows (code + 3000).</summary>
        public static int DisplayCode(int code) => code + 3000;

        /// <summary>A short name for logs.</summary>
        public static string Describe(int code) => code switch
        {
            CharacterAlreadyLoggedIn => "CHARACTER_ALREADY_LOGGED_IN",
            WorldIsFull => "WORLD_IS_FULL",
            ProtocolNotSupported => "PROTOCOL_NOT_SUPPORTED",
            CommunicationError => "COMMUNICATION_ERROR",
            PasswordIncorrect => "PASSWORD_INCORRECT",
            UnableToConnectToWorldServer => "UNABLE_TO_CONNECT_TO_WORLD_SERVER",
            CharacterNameUnavailable => "CHARACTER_NAME_UNAVAILABLE",
            FailedToRegisterWithNameServer => "FAILED_TO_REGISTER_WITH_THE_NAME_SERVER",
            CharacterParametersIncorrect => "CHARACTERS_PARAMETERS_ARE_INCORRECT",
            GameDataUpdated => "GAMES_DATA_HAS_BEEN_UPDATED",
            CouldNotConnectToLobbyServer => "COULD_NOT_CONNECT_TO_LOBBY_SERVER",
            _ => "UNKNOWN",
        };
    }

    /// <summary>
    /// A lobby request the server refused with S2C 0x04 (<see cref="ErrorCode"/> set), or that failed on the wire
    /// (no reply, closed connection: <see cref="ErrorCode"/> 0).
    /// </summary>
    public sealed class LobbyRequestException : InvalidOperationException
    {
        public LobbyRequestException(string request, int errorCode, string message, Exception? inner = null)
            : base(message, inner)
        {
            Request = request;
            ErrorCode = errorCode;
        }

        /// <summary>The request that failed ("select", "delete", "name check"...).</summary>
        public string Request { get; }

        /// <summary>The server's error code (0x04 <c>err_code</c>), 0 for a transport failure.</summary>
        public int ErrorCode { get; }

        /// <summary>Whether the server answered with an error code (as opposed to a lost connection).</summary>
        public bool IsServerError => ErrorCode != 0;

        /// <summary>
        /// Whether the server closed the connection instead of answering (as opposed to a timeout or an unexpected reply):
        /// a request that changes nothing can then be sent again on a new connection (#1401).
        /// </summary>
        public bool ConnectionClosed { get; init; }

        /// <summary>
        /// What the message window says for a failure that is neither a server code nor simply a lost connection (a new
        /// one-time code is needed, the character list changed); null for the usual "connection lost" text.
        /// </summary>
        public string? PlayerMessage { get; init; }

        /// <summary>The lobby has to log in again and the account's one-time code was used already (#1401): the player must give a new one.</summary>
        public static LobbyRequestException NewCodeNeeded() =>
            new("reconnect", 0, "The lobby connection was closed and this account needs a new one-time code to log in again.")
            {
                PlayerMessage = "The server closed the connection. Enter a new one-time code on this profile's card in the launcher, then try again.",
            };

        public static LobbyRequestException FromServer(string request, int code) =>
            new(request, code, $"Lobby {request} failed: server returned error code {code} ({LobbyErrorCode.Describe(code)}, FFXI-{LobbyErrorCode.DisplayCode(code)}).");
    }
}
