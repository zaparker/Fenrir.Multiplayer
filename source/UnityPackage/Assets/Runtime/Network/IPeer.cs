using System.Net;

namespace Fenrir.Multiplayer
{
    /// <summary>
    /// General peer - identifies the remote connection
    /// </summary>
    public interface IPeer
    {
        /// <summary>
        /// Unique peer id
        /// </summary>
        string Id { get; }
        
        /// <summary>
        /// Remote address used by this conection
        /// </summary>
        EndPoint EndPoint { get; }

        /// <summary>
        /// Current maximum size of a single packet sent to this peer, in bytes, including protocol headers.
        /// Unreliable messages that do not fit into a single packet can not be sent.
        /// This value can increase while connection is open, as larger packets are confirmed to be delivered.
        /// </summary>
        int Mtu { get; }

        /// <summary>
        /// If set to true, outgoing messages will contain debug info.
        /// Setting this to true affects performance and should be disabled in production builds.
        /// </summary>
        bool WriteDebugInfo { get; set; }
    }
}
