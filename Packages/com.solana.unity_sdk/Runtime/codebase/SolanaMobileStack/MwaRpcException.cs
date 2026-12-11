using System;
using Newtonsoft.Json.Linq;
using UnityEngine.Scripting;

// ReSharper disable once CheckNamespace
namespace Solana.Unity.SDK
{
    /// <summary>
    /// A JSON-RPC error returned by the wallet endpoint, carrying the numeric
    /// <see cref="Code"/> so callers can branch on protocol errors rather than
    /// string-matching messages. For example
    /// <see cref="MwaErrorCodes.MethodNotFound"/> (-32601) means the wallet does
    /// not implement the requested method (e.g. <c>sign_and_send_transactions</c>).
    /// </summary>
    [Preserve]
    public class MwaRpcException : Exception
    {
        /// <summary>The JSON-RPC / MWA error code (see <see cref="MwaErrorCodes"/>).</summary>
        public long Code { get; }

        /// <summary>Optional structured error payload (e.g. -4's partial `signatures`).</summary>
        public JToken Data { get; }

        public MwaRpcException(long code, string message, JToken data = null) : base(message)
        {
            Code = code;
            Data = data;
        }
    }

    /// <summary>
    /// Thrown when an MWA operation is started while another is already in flight. Only one
    /// wallet interaction can run at a time (it launches the wallet UI), so concurrent calls
    /// fail fast rather than racing two associations.
    /// </summary>
    [Preserve]
    public class OperationInFlightException : InvalidOperationException
    {
        public OperationInFlightException(string operation)
            : base($"[MWA] An MWA operation is already in progress; '{operation}' cannot start.") { }
    }

    /// <summary>
    /// MWA JSON-RPC error codes, verified against the 2.0 spec. The standard
    /// JSON-RPC codes are negative five-digit values; the protocol-specific ones
    /// are small negatives.
    /// </summary>
    public static class MwaErrorCodes
    {
        // Standard JSON-RPC.
        public const long InvalidParams = -32602;
        public const long MethodNotFound = -32601;

        // MWA protocol-specific.
        public const long AuthorizationFailed = -1;
        public const long InvalidPayloads = -2;
        public const long NotSigned = -3;
        public const long NotSubmitted = -4;
        public const long NotCloned = -5; // clone_authorization declined by the wallet
        public const long TooManyPayloads = -6;
        public const long ChainNotSupported = -7;

        // Client-local sentinel (not part of the MWA spec, never sent by a wallet) — kept clear
        // of both the -1..-7 protocol range and the -32xxx JSON-RPC range so it cannot collide
        // with a real wallet-reported code. It names the one case with no onActivityResult hook:
        // focus came back to Unity before the wallet's websocket ever connected (see
        // LocalAssociationScenario.OnApplicationFocusChanged/_focusReturnedBeforeConnect). The
        // name predates P12, when that could only mean the OS chooser was dismissed.
        public const long ChooserAborted = -100;

        // Another client-local sentinel, same reasoning as ChooserAborted: once the local
        // WebSocket session is already open (past the chooser, past connecting), the wallet app
        // has no dedicated "user closed/backgrounded me mid-approval" RPC error — closing or
        // erroring out the socket without ever sending a JSON-RPC response (see
        // LocalAssociationScenario.OnWsClose/OnWsError) is the only signal available, and it's
        // ambiguous the same way AuthorizationFailed is (could be the user dismissing the
        // wallet's own approval screen via its close affordance rather than tapping Reject, or a
        // genuine connection drop) — named so callers can still treat it as a cancel, the best
        // available read, consistent with how ChooserAborted/AuthorizationFailed are already
        // treated (see WalletConnect.cs).
        public const long SessionClosed = -101;

        // Third client-local sentinel; -102 stays free rather than reused — a sentinel patch #58
        // deleted had it, and it still appears in saved logcat captures. Raised ONLY while
        // dialling; never once the wallet has answered, or approvals would be timed out.
        public const long WalletNeverAnswered = -103;
    }
}
