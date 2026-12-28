using Fenrir.Multiplayer.Tests.Fixtures;
using LiteNetLib;
using LiteNetLib.Utils;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;

namespace Fenrir.Multiplayer.Tests
{
    /// <summary>
    /// Tests the size of messages on the wire. One end of each connection is a bare LiteNetLib
    /// socket, so the tests see the exact bytes that were sent, before Fenrir reads them.
    /// </summary>
    [TestClass]
    public class MessageSizeIntegrationTests
    {
        private const int TestTimeout = 5000;

        // Message type and flags (1), type hash (8), channel (1), "has data" flag of the serializer (1)
        private const int MessageHeaderSize = 11;

        // LiteNetLib header of an unreliable packet
        private const int UnreliableHeaderSize = 1;

        [DataTestMethod, Timeout(TestTimeout)]
        [DataRow(0, MessageDeliveryMethod.ReliableOrdered)]
        [DataRow(100, MessageDeliveryMethod.ReliableOrdered)]
        [DataRow(3000, MessageDeliveryMethod.ReliableOrdered)] // Fragmented
        [DataRow(0, MessageDeliveryMethod.Unreliable)]
        [DataRow(100, MessageDeliveryMethod.Unreliable)]
        [DataRow(600, MessageDeliveryMethod.Unreliable)]
        public async Task ServerPeer_SendEvent_SendsOnlyWrittenBytes(int payloadSize, MessageDeliveryMethod deliveryMethod)
        {
            using var logger = new TestLogger();
            using var networkServer = new NetworkServer(logger) { BindPort = 27018 };
            using var client = new RawEndpoint();
            IServerPeer serverPeer = await Connect(networkServer, client);

            serverPeer.SendEvent(new SizedMessage(payloadSize), deliveryMethod: deliveryMethod);

            byte[] message = await client.Receive();
            Assert.AreEqual(MessageHeaderSize + payloadSize, message.Length);
        }

        [TestMethod, Timeout(TestTimeout)]
        public async Task ServerPeer_SendEvent_DoesNotSendBytesOfPreviousMessage()
        {
            using var logger = new TestLogger();
            using var networkServer = new NetworkServer(logger) { BindPort = 27018 };
            using var client = new RawEndpoint();
            IServerPeer serverPeer = await Connect(networkServer, client);

            // Both messages are written with the same pooled writer
            serverPeer.SendEvent(new SizedMessage(500));
            serverPeer.SendEvent(new SizedMessage(5));

            Assert.AreEqual(MessageHeaderSize + 500, (await client.Receive()).Length);
            Assert.AreEqual(MessageHeaderSize + 5, (await client.Receive()).Length);
        }

        [TestMethod, Timeout(TestTimeout)]
        public async Task ServerPeer_SendEvent_SendsUnreliableMessageThatFillsMtu()
        {
            using var logger = new TestLogger();
            using var networkServer = new NetworkServer(logger) { BindPort = 27018 };
            using var client = new RawEndpoint();
            IServerPeer serverPeer = await Connect(networkServer, client);

            int messageSize = serverPeer.Mtu - UnreliableHeaderSize;
            serverPeer.SendEvent(new SizedMessage(messageSize - MessageHeaderSize), deliveryMethod: MessageDeliveryMethod.Unreliable);

            byte[] message = await client.Receive();
            Assert.AreEqual(messageSize, message.Length);
        }

        [TestMethod, Timeout(TestTimeout)]
        public async Task ServerPeer_Mtu_ReturnsMtuOfConnection()
        {
            using var logger = new TestLogger();
            using var networkServer = new NetworkServer(logger) { BindPort = 27018 };
            using var client = new RawEndpoint();
            IServerPeer serverPeer = await Connect(networkServer, client);

            // LiteNetLib starts at 1024 and only raises the MTU as it probes the connection
            Assert.IsTrue(serverPeer.Mtu >= 1024 && serverPeer.Mtu <= NetConstants.MaxPacketSize, $"unexpected MTU: {serverPeer.Mtu}");
        }

        [TestMethod, Timeout(TestTimeout)]
        public async Task ClientPeer_SendRequest_SendsOnlyWrittenBytes()
        {
            using var logger = new TestLogger();
            using var server = new RawEndpoint();
            server.Start(27018);
            using var networkClient = new NetworkClient(logger);
            await networkClient.Connect(new ServerInfo()
            {
                Hostname = "127.0.0.1",
                ServerId = "test_id",
                Protocols = new ProtocolInfo[]
                {
                    new ProtocolInfo(ProtocolType.LiteNet, new LiteNet.LiteNetProtocolConnectionData(27018))
                }
            });
            networkClient.Peer.WriteDebugInfo = false;

            networkClient.Peer.SendRequest(new SizedMessage(100), deliveryMethod: MessageDeliveryMethod.Unreliable);

            byte[] message = await server.Receive();
            Assert.AreEqual(MessageHeaderSize + 100, message.Length);
            Assert.IsTrue(networkClient.Peer.Mtu >= 1024 && networkClient.Peer.Mtu <= NetConstants.MaxPacketSize, $"unexpected MTU: {networkClient.Peer.Mtu}");
        }

        private static async Task<IServerPeer> Connect(NetworkServer networkServer, RawEndpoint client)
        {
            var tcs = new TaskCompletionSource<IServerPeer>(TaskCreationOptions.RunContinuationsAsynchronously);
            networkServer.PeerConnected += (sender, e) => tcs.TrySetResult(e.Peer);
            networkServer.Start();

            client.Connect(27018);

            IServerPeer serverPeer = await tcs.Task;
            serverPeer.WriteDebugInfo = false; // Debug info adds a string to each message
            return serverPeer;
        }

        #region Fixtures
        /// <summary>
        /// Message with a payload of an exact size
        /// </summary>
        class SizedMessage : IEvent, IRequest, IByteStreamSerializable
        {
            private readonly int _size;

            public SizedMessage(int size)
            {
                _size = size;
            }

            public void Deserialize(IByteStreamReader reader) => throw new NotSupportedException();

            public void Serialize(IByteStreamWriter writer)
            {
                // Written in small pieces, like message fields, so that the buffer grows by doubling
                for (int i = 0; i < _size; i++)
                {
                    writer.Write((byte)0xAB);
                }
            }
        }

        /// <summary>
        /// LiteNetLib socket that records the messages it receives
        /// </summary>
        class RawEndpoint : IDisposable
        {
            private readonly EventBasedNetListener _listener = new EventBasedNetListener();
            private readonly NetManager _netManager;
            private readonly ConcurrentQueue<byte[]> _messages = new ConcurrentQueue<byte[]>();

            public RawEndpoint()
            {
                _netManager = new NetManager(_listener) { AutoRecycle = true, UnsyncedEvents = true };
                _listener.ConnectionRequestEvent += request => request.Accept();
                _listener.NetworkReceiveEvent += (peer, reader, channel, deliveryMethod) => _messages.Enqueue(reader.GetRemainingBytes());
            }

            public void Start(int port) => _netManager.Start(port);

            public void Connect(int port)
            {
                var connectionData = new NetDataWriter();
                connectionData.Put(1); // Protocol version
                connectionData.Put("test_client"); // Client id

                _netManager.Start();
                _netManager.Connect("127.0.0.1", port, connectionData);
            }

            public async Task<byte[]> Receive()
            {
                byte[] message;
                while (!_messages.TryDequeue(out message))
                {
                    await Task.Delay(5);
                }

                return message;
            }

            public void Dispose() => _netManager.Stop();
        }
        #endregion
    }
}
