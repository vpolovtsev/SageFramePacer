// SageFramePacer, 2026. GPL-3.0-or-later.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace SageFramePacer
{
    internal static class VirtualLanCodec
    {
        public const byte Magic0 = (byte)'S';
        public const byte Magic1 = (byte)'P';
        public const byte ProtoVersion = 1;
        public const byte FlagBroadcast = 1;
        public const int HeaderSize = 8;
        public const int SteamChannel = 42;
        public const int SendFlags = 1 | 32; // UnreliableNoNagle | AutoRestartBrokenSession
        public const ushort LanPortMin = 8086;
        public const ushort LanPortMax = 8093;

        public static byte[] Pack(ushort srcPort, ushort dstPort, bool broadcast, byte[] payload, int offset, int length)
        {
            if (payload == null) throw new ArgumentNullException("payload");
            if (offset < 0 || length < 0 || offset + length > payload.Length)
                throw new ArgumentOutOfRangeException("length");
            byte[] wire = new byte[HeaderSize + length];
            wire[0] = Magic0;
            wire[1] = Magic1;
            wire[2] = ProtoVersion;
            wire[3] = broadcast ? FlagBroadcast : (byte)0;
            wire[4] = (byte)(srcPort & 0xFF);
            wire[5] = (byte)(srcPort >> 8);
            wire[6] = (byte)(dstPort & 0xFF);
            wire[7] = (byte)(dstPort >> 8);
            if (length > 0) Buffer.BlockCopy(payload, offset, wire, HeaderSize, length);
            return wire;
        }

        public static bool TryUnpack(byte[] packet, int length, out ushort srcPort, out ushort dstPort, out bool broadcast, out byte[] payload)
        {
            srcPort = 0;
            dstPort = 0;
            broadcast = false;
            payload = null;
            if (packet == null || length < HeaderSize || length > packet.Length) return false;
            if (packet[0] != Magic0 || packet[1] != Magic1 || packet[2] != ProtoVersion) return false;
            broadcast = (packet[3] & FlagBroadcast) != 0;
            srcPort = (ushort)(packet[4] | (packet[5] << 8));
            dstPort = (ushort)(packet[6] | (packet[7] << 8));
            int bodyLen = length - HeaderSize;
            payload = new byte[bodyLen];
            if (bodyLen > 0) Buffer.BlockCopy(packet, HeaderSize, payload, 0, bodyLen);
            return true;
        }

        // Returns 10.240.b2.b3 in network byte order (little-endian uint: b0=10, b1=240, b2, b3).
        public static uint SteamIdToVirtualIp(ulong steamId)
        {
            uint acc = (uint)(steamId & 0xFFFFFFFFUL);
            uint h = unchecked((acc ^ (acc >> 16)) * 2654435761u);
            uint b2 = (h >> 8) & 0xFFu;
            uint b3 = 1u + (h % 254u);
            return 10u | (240u << 8) | (b2 << 16) | (b3 << 24);
        }

        public static uint ResolveCollision(uint baseNetIp, HashSet<uint> used)
        {
            uint b2 = (baseNetIp >> 16) & 0xFFu;
            uint b3 = (baseNetIp >> 24) & 0xFFu;
            if (b3 < 1u || b3 > 254u) b3 = 1u;
            for (int i = 0; i < 256 * 254; i++)
            {
                uint candidate = 10u | (240u << 8) | (b2 << 16) | (b3 << 24);
                if (used == null || !used.Contains(candidate)) return candidate;
                b3++;
                if (b3 > 254u)
                {
                    b3 = 1u;
                    b2 = (b2 + 1u) & 0xFFu;
                }
            }
            return baseNetIp;
        }

        public static bool IsVirtualIp(uint netAddr)
        {
            return (netAddr & 0xFFFFu) == 0xF00Au;
        }

        public static bool IsBroadcastIp(uint netAddr)
        {
            return netAddr == 0xFFFFFFFFu || (IsVirtualIp(netAddr) && (netAddr >> 24) == 0xFFu) || netAddr == 0xFFFFF00Au;
        }

        public static string FormatIp(uint netAddr)
        {
            return string.Format("{0}.{1}.{2}.{3}",
                netAddr & 0xFFu,
                (netAddr >> 8) & 0xFFu,
                (netAddr >> 16) & 0xFFu,
                (netAddr >> 24) & 0xFFu);
        }

        public static bool TryParseVirtualIp(string s, out uint netAddr)
        {
            netAddr = 0;
            if (string.IsNullOrEmpty(s)) return false;
            string[] parts = s.Trim().Split('.');
            if (parts.Length != 4) return false;
            byte[] b = new byte[4];
            for (int i = 0; i < 4; i++)
                if (!byte.TryParse(parts[i], out b[i])) return false;
            uint addr = (uint)b[0] | ((uint)b[1] << 8) | ((uint)b[2] << 16) | ((uint)b[3] << 24);
            if (!IsVirtualIp(addr) || b[3] == 0 || b[3] == 255) return false;
            netAddr = addr;
            return true;
        }

        public static ulong ParseConnectLobbyArg(string cmdLine)
        {
            if (string.IsNullOrWhiteSpace(cmdLine)) return 0;
            string trimmed = cmdLine.Trim();
            ulong direct;
            if (ulong.TryParse(trimmed, out direct) && direct != 0) return direct;

            int idx = trimmed.IndexOf("+connect_lobby", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return 0;
            int pos = idx + "+connect_lobby".Length;
            while (pos < trimmed.Length && (trimmed[pos] == ' ' || trimmed[pos] == '\t' || trimmed[pos] == '=' || trimmed[pos] == '"'))
                pos++;
            int end = pos;
            while (end < trimmed.Length && trimmed[end] >= '0' && trimmed[end] <= '9')
                end++;
            if (end == pos) return 0;
            ulong parsed;
            return ulong.TryParse(trimmed.Substring(pos, end - pos), out parsed) ? parsed : 0;
        }
    }

    internal enum OutboundAction
    {
        PassThrough,
        Handled,
        HandledAndPassThrough
    }

    internal sealed class PeerInfo
    {
        public ulong SteamId;
        public uint VirtualIp;
        public ushort LanPort;
        public string Name;
    }

    internal sealed class VirtualLanRouter
    {
        const int MaxQueuePackets = 512;

        sealed class InboundPacket
        {
            public uint SrcIp;
            public ushort SrcPort;
            public byte[] Payload;
        }

        sealed class SocketState
        {
            public IntPtr Handle;
            public ushort BoundPort;
            public bool BoundVirtual;
            public bool AllowBroadcast;
            public readonly Queue<InboundPacket> Inbound = new Queue<InboundPacket>();
        }

        readonly object sync = new object();
        readonly Dictionary<ulong, PeerInfo> peersBySteamId = new Dictionary<ulong, PeerInfo>();
        readonly Dictionary<uint, ulong> steamIdByVirtualIp = new Dictionary<uint, ulong>();
        readonly Dictionary<IntPtr, SocketState> sockets = new Dictionary<IntPtr, SocketState>();

        public ulong LocalSteamId;
        public uint LocalVirtualIp;
        public bool AllowSelfLoopback { get; set; }
        public Action<ulong, byte[], int> SendToPeer;
        public Action<ushort> OnLanPortChanged;

        ushort activeLanPort;

        public bool IsPeer(ulong steamId)
        {
            lock (sync) return peersBySteamId.ContainsKey(steamId);
        }

        public bool IsTrackedSocket(IntPtr s)
        {
            lock (sync) return sockets.ContainsKey(s);
        }

        public void UpdatePeers(IEnumerable<PeerInfo> peers)
        {
            lock (sync)
            {
                peersBySteamId.Clear();
                steamIdByVirtualIp.Clear();
                if (peers == null) return;
                foreach (PeerInfo p in peers)
                {
                    if (p == null || p.SteamId == 0 || p.VirtualIp == 0) continue;
                    peersBySteamId[p.SteamId] = new PeerInfo
                    {
                        SteamId = p.SteamId,
                        VirtualIp = p.VirtualIp,
                        LanPort = p.LanPort != 0 ? p.LanPort : VirtualLanCodec.LanPortMin,
                        Name = p.Name ?? ""
                    };
                    steamIdByVirtualIp[p.VirtualIp] = p.SteamId;
                }
            }
        }

        public void RegisterSocket(IntPtr s)
        {
            lock (sync)
            {
                if (!sockets.ContainsKey(s))
                    sockets[s] = new SocketState { Handle = s };
            }
        }

        public void UnregisterSocket(IntPtr s)
        {
            ushort notifyPort = 0;
            bool notify = false;
            lock (sync)
            {
                SocketState st;
                if (sockets.TryGetValue(s, out st))
                {
                    sockets.Remove(s);
                    if (st.BoundPort >= VirtualLanCodec.LanPortMin && st.BoundPort <= VirtualLanCodec.LanPortMax && st.BoundPort == activeLanPort)
                    {
                        activeLanPort = 0;
                        foreach (SocketState other in sockets.Values)
                        {
                            if (other.BoundPort >= VirtualLanCodec.LanPortMin && other.BoundPort <= VirtualLanCodec.LanPortMax)
                            {
                                activeLanPort = other.BoundPort;
                                break;
                            }
                        }
                        notifyPort = activeLanPort;
                        notify = true;
                    }
                }
            }
            if (notify && OnLanPortChanged != null) OnLanPortChanged(notifyPort);
        }

        public void OnBind(IntPtr s, ushort assignedPort, bool boundVirtual)
        {
            bool notify = false;
            lock (sync)
            {
                SocketState st;
                if (!sockets.TryGetValue(s, out st))
                {
                    st = new SocketState { Handle = s };
                    sockets[s] = st;
                }
                st.BoundPort = assignedPort;
                st.BoundVirtual = boundVirtual;
                if (assignedPort >= VirtualLanCodec.LanPortMin && assignedPort <= VirtualLanCodec.LanPortMax && assignedPort != activeLanPort)
                {
                    activeLanPort = assignedPort;
                    notify = true;
                }
            }
            if (notify && OnLanPortChanged != null) OnLanPortChanged(assignedPort);
        }

        public void OnSetBroadcast(IntPtr s, bool enable)
        {
            lock (sync)
            {
                SocketState st;
                if (sockets.TryGetValue(s, out st))
                    st.AllowBroadcast = enable;
            }
        }

        public bool TryGetVirtualSockName(IntPtr s, out uint virtualIp)
        {
            virtualIp = 0;
            lock (sync)
            {
                SocketState st;
                if (LocalVirtualIp != 0 && sockets.TryGetValue(s, out st) && st.BoundVirtual)
                {
                    virtualIp = LocalVirtualIp;
                    return true;
                }
            }
            return false;
        }

        public OutboundAction RouteOutbound(IntPtr s, ushort fallbackSrcPort, uint dstNetIp, ushort dstHostPort, byte[] data, int length)
        {
            uint localIp;
            ushort srcPort;
            List<ulong> targets = null;
            ulong singleTarget = 0;
            bool enqueueLocal = false;
            bool broadcast = VirtualLanCodec.IsBroadcastIp(dstNetIp);
            Action<ulong, byte[], int> sender = SendToPeer;

            lock (sync)
            {
                localIp = LocalVirtualIp;
                if (localIp == 0) return OutboundAction.PassThrough;
                SocketState st;
                sockets.TryGetValue(s, out st);
                srcPort = (st != null && st.BoundPort != 0) ? st.BoundPort : fallbackSrcPort;

                if (broadcast)
                {
                    bool isLanPort = dstHostPort >= VirtualLanCodec.LanPortMin && dstHostPort <= VirtualLanCodec.LanPortMax;
                    foreach (PeerInfo p in peersBySteamId.Values)
                    {
                        if (p.SteamId == LocalSteamId) continue;
                        if (isLanPort)
                        {
                            ushort peerPort = p.LanPort != 0 ? p.LanPort : VirtualLanCodec.LanPortMin;
                            if (dstHostPort != peerPort) continue;
                        }
                        if (targets == null) targets = new List<ulong>();
                        targets.Add(p.SteamId);
                    }
                    if (targets == null)
                    {
                        // Check whether any remote peer exists at all (if dedup skipped this port, still mark Handled).
                        bool hasRemote = false;
                        foreach (PeerInfo p in peersBySteamId.Values)
                            if (p.SteamId != LocalSteamId) { hasRemote = true; break; }
                        if (!hasRemote)
                            return dstNetIp == 0xFFFFFFFFu ? OutboundAction.PassThrough : OutboundAction.Handled;
                        return OutboundAction.Handled;
                    }
                }
                else if (dstNetIp == localIp)
                {
                    enqueueLocal = true;
                }
                else if (VirtualLanCodec.IsVirtualIp(dstNetIp))
                {
                    steamIdByVirtualIp.TryGetValue(dstNetIp, out singleTarget);
                    if (singleTarget == 0) return OutboundAction.Handled;
                }
                else
                {
                    return OutboundAction.PassThrough;
                }
            }

            if (enqueueLocal)
            {
                byte[] copy = new byte[length];
                if (length > 0) Buffer.BlockCopy(data, 0, copy, 0, length);
                lock (sync) EnqueueLocked(localIp, srcPort, dstHostPort, false, copy);
                return OutboundAction.Handled;
            }

            if (sender == null) return OutboundAction.Handled;
            if (broadcast)
            {
                byte[] wire = VirtualLanCodec.Pack(srcPort, dstHostPort, true, data, 0, length);
                foreach (ulong peerId in targets)
                    sender(peerId, wire, wire.Length);
                return OutboundAction.Handled;
            }
            else
            {
                byte[] wire = VirtualLanCodec.Pack(srcPort, dstHostPort, false, data, 0, length);
                sender(singleTarget, wire, wire.Length);
                return OutboundAction.Handled;
            }
        }

        public bool DeliverInbound(ulong senderSteamId, byte[] wirePacket, int length)
        {
            ushort srcPort, dstPort;
            bool broadcast;
            byte[] payload;
            if (!VirtualLanCodec.TryUnpack(wirePacket, length, out srcPort, out dstPort, out broadcast, out payload))
                return false;

            lock (sync)
            {
                uint senderIp;
                PeerInfo peer;
                if (peersBySteamId.TryGetValue(senderSteamId, out peer))
                {
                    senderIp = peer.VirtualIp;
                }
                else if (AllowSelfLoopback && senderSteamId == LocalSteamId && LocalVirtualIp != 0)
                {
                    senderIp = LocalVirtualIp;
                }
                else
                {
                    return false;
                }
                return EnqueueLocked(senderIp, srcPort, dstPort, broadcast, payload);
            }
        }

        bool EnqueueLocked(uint srcIp, ushort srcPort, ushort dstPort, bool broadcast, byte[] payload)
        {
            SocketState target = null;
            foreach (SocketState st in sockets.Values)
            {
                if (st.BoundPort == dstPort)
                {
                    target = st;
                    break;
                }
            }
            if (target == null && broadcast && dstPort >= VirtualLanCodec.LanPortMin && dstPort <= VirtualLanCodec.LanPortMax)
            {
                foreach (SocketState st in sockets.Values)
                {
                    if (st.BoundPort >= VirtualLanCodec.LanPortMin && st.BoundPort <= VirtualLanCodec.LanPortMax)
                    {
                        target = st;
                        break;
                    }
                }
            }
            if (target == null) return false;
            if (target.Inbound.Count >= MaxQueuePackets) target.Inbound.Dequeue();
            target.Inbound.Enqueue(new InboundPacket { SrcIp = srcIp, SrcPort = srcPort, Payload = payload });
            return true;
        }

        public bool TryDequeueInbound(IntPtr s, out uint srcNetIp, out ushort srcHostPort, out byte[] payload)
        {
            srcNetIp = 0;
            srcHostPort = 0;
            payload = null;
            lock (sync)
            {
                SocketState st;
                if (!sockets.TryGetValue(s, out st) || st.Inbound.Count == 0) return false;
                InboundPacket pkt = st.Inbound.Dequeue();
                srcNetIp = pkt.SrcIp;
                srcHostPort = pkt.SrcPort;
                payload = pkt.Payload;
                return true;
            }
        }

        public int PeekInboundSize(IntPtr s)
        {
            lock (sync)
            {
                SocketState st;
                if (!sockets.TryGetValue(s, out st) || st.Inbound.Count == 0) return 0;
                return st.Inbound.Peek().Payload.Length;
            }
        }

        public bool HasInbound(IntPtr s)
        {
            lock (sync)
            {
                SocketState st;
                return sockets.TryGetValue(s, out st) && st.Inbound.Count > 0;
            }
        }
    }

    internal sealed class SteamNative
    {
        public const int CbGameLobbyJoinRequested = 333;
        public const int CbLobbyEnter = 504;
        public const int CbLobbyDataUpdate = 505;
        public const int CbLobbyChatUpdate = 506;

        public const int MsgReleaseOffset = 0xB4;
        public const int MsgDataOffset = 0x00;
        public const int MsgSizeOffset = 0x04;
        public const int MsgIdentityOffset = 0x0C;

        public const int LobbyTypeFriendsOnly = 1;
        public const int LobbyEnterSuccess = 1;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int InitFlatFn(IntPtr errMsg1024);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int GetHSteamUserFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void RunCallbacksFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void RegisterCallbackFn(IntPtr pCallback, int iCallback);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void UnregisterCallbackFn(IntPtr pCallback);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate IntPtr GetIfaceFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate ulong GetSteamIdFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate IntPtr GetPersonaNameFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate IntPtr GetFriendPersonaNameFn(IntPtr self, ulong friendId);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public delegate bool SetRichPresenceFn(IntPtr self, [MarshalAs(UnmanagedType.LPStr)] string key, [MarshalAs(UnmanagedType.LPStr)] string value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void ClearRichPresenceFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void ActivateInviteDialogFn(IntPtr self, ulong lobbyId);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate ulong CreateLobbyFn(IntPtr self, int lobbyType, int maxMembers);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate ulong JoinLobbyFn(IntPtr self, ulong lobbyId);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void LeaveLobbyFn(IntPtr self, ulong lobbyId);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public delegate bool SetLobbyDataFn(IntPtr self, ulong lobbyId, [MarshalAs(UnmanagedType.LPStr)] string key, [MarshalAs(UnmanagedType.LPStr)] string value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void SetLobbyMemberDataFn(IntPtr self, ulong lobbyId, [MarshalAs(UnmanagedType.LPStr)] string key, [MarshalAs(UnmanagedType.LPStr)] string value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate IntPtr GetLobbyMemberDataFn(IntPtr self, ulong lobbyId, ulong userId, [MarshalAs(UnmanagedType.LPStr)] string key);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int GetNumLobbyMembersFn(IntPtr self, ulong lobbyId);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate ulong GetLobbyMemberByIndexFn(IntPtr self, ulong lobbyId, int idx);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate ulong GetLobbyOwnerFn(IntPtr self, ulong lobbyId);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int GetLaunchCommandLineFn(IntPtr self, IntPtr buf, int bufSize);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate IntPtr GetLaunchQueryParamFn(IntPtr self, [MarshalAs(UnmanagedType.LPStr)] string key);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int SendMessageToUserFn(IntPtr self, IntPtr ident, IntPtr data, uint cbData, int flags, int channel);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int ReceiveMessagesOnChannelFn(IntPtr self, int channel, IntPtr[] outMsgs, int maxMsgs);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public delegate bool AcceptSessionWithUserFn(IntPtr self, IntPtr ident);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public delegate bool CloseSessionWithUserFn(IntPtr self, IntPtr ident);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void InitRelayNetworkAccessFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int GetRelayNetworkStatusFn(IntPtr self, IntPtr details);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public delegate bool SetGlobalSessionCbFn(IntPtr self, IntPtr callbackFn);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void GlobalSessionCb(IntPtr pInfo);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void SetSteamId64Fn(IntPtr ident, ulong steamId);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate ulong GetSteamId64Fn(IntPtr ident);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate void ReleaseMsgFn(IntPtr msg);

        // MSVC x86 CCallbackBase vtable targets (called via __thiscall -> __stdcall trampolines)
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        public delegate void CbRun3Fn(IntPtr self, IntPtr pvParam, int bIOFailure, ulong hCall);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        public delegate void CbRun1Fn(IntPtr self, IntPtr pvParam);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        public delegate int CbGetSizeFn(IntPtr self);

        public sealed class CallbackSlot
        {
            public IntPtr NativePtr;
            public int CallbackId;
            public int SizeBytes;
            public Action<IntPtr> Handler;
        }

        public IntPtr Module;
        public InitFlatFn InitFlat;
        public GetHSteamUserFn GetHSteamUser;
        public RunCallbacksFn RunCallbacks;
        public RegisterCallbackFn RegisterCallback;
        public UnregisterCallbackFn UnregisterCallback;

        public IntPtr User, Friends, Matchmaking, Apps, NetMessages, NetUtils;

        public GetSteamIdFn GetSteamId;
        public GetPersonaNameFn GetPersonaName;
        public GetFriendPersonaNameFn GetFriendPersonaName;
        public SetRichPresenceFn SetRichPresence;
        public ClearRichPresenceFn ClearRichPresence;
        public ActivateInviteDialogFn ActivateInviteDialog;

        public CreateLobbyFn CreateLobby;
        public JoinLobbyFn JoinLobby;
        public LeaveLobbyFn LeaveLobby;
        public SetLobbyDataFn SetLobbyData;
        public SetLobbyMemberDataFn SetLobbyMemberData;
        public GetLobbyMemberDataFn GetLobbyMemberData;
        public GetNumLobbyMembersFn GetNumLobbyMembers;
        public GetLobbyMemberByIndexFn GetLobbyMemberByIndex;
        public GetLobbyOwnerFn GetLobbyOwner;

        public GetLaunchCommandLineFn GetLaunchCommandLine;
        public GetLaunchQueryParamFn GetLaunchQueryParam;

        public SendMessageToUserFn SendMessageToUser;
        public ReceiveMessagesOnChannelFn ReceiveMessagesOnChannel;
        public AcceptSessionWithUserFn AcceptSessionWithUser;
        public CloseSessionWithUserFn CloseSessionWithUser;

        public InitRelayNetworkAccessFn InitRelayNetworkAccess;
        public GetRelayNetworkStatusFn GetRelayNetworkStatus;
        public SetGlobalSessionCbFn SetGlobalMsgSessionRequest;
        public SetGlobalSessionCbFn SetGlobalMsgSessionFailed;

        public SetSteamId64Fn SetSteamId64;
        public GetSteamId64Fn GetSteamId64;
        public ReleaseMsgFn ReleaseMsg;

        // Keep callback delegates & native blocks rooted for the lifetime of the process.
        static readonly Dictionary<IntPtr, CallbackSlot> slots = new Dictionary<IntPtr, CallbackSlot>();
        static CbRun3Fn run3Delegate;
        static CbRun1Fn run1Delegate;
        static CbGetSizeFn getSizeDelegate;
        static IntPtr sharedVtable;
        static IntPtr trampMem;
        static GlobalSessionCb sessionReqDelegate;
        static GlobalSessionCb sessionFailDelegate;

        static T Resolve<T>(IntPtr module, string name) where T : class
        {
            IntPtr p = GetProcAddress(module, name);
            if (p == IntPtr.Zero) throw new EntryPointNotFoundException("Missing Steam export: " + name);
            return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        public static SteamNative Attach(IntPtr module)
        {
            var s = new SteamNative { Module = module };
            s.InitFlat = Resolve<InitFlatFn>(module, "SteamAPI_InitFlat");
            s.GetHSteamUser = Resolve<GetHSteamUserFn>(module, "SteamAPI_GetHSteamUser");
            s.RunCallbacks = Resolve<RunCallbacksFn>(module, "SteamAPI_RunCallbacks");
            s.RegisterCallback = Resolve<RegisterCallbackFn>(module, "SteamAPI_RegisterCallback");
            s.UnregisterCallback = Resolve<UnregisterCallbackFn>(module, "SteamAPI_UnregisterCallback");

            s.GetSteamId = Resolve<GetSteamIdFn>(module, "SteamAPI_ISteamUser_GetSteamID");
            s.GetPersonaName = Resolve<GetPersonaNameFn>(module, "SteamAPI_ISteamFriends_GetPersonaName");
            s.GetFriendPersonaName = Resolve<GetFriendPersonaNameFn>(module, "SteamAPI_ISteamFriends_GetFriendPersonaName");
            s.SetRichPresence = Resolve<SetRichPresenceFn>(module, "SteamAPI_ISteamFriends_SetRichPresence");
            s.ClearRichPresence = Resolve<ClearRichPresenceFn>(module, "SteamAPI_ISteamFriends_ClearRichPresence");
            s.ActivateInviteDialog = Resolve<ActivateInviteDialogFn>(module, "SteamAPI_ISteamFriends_ActivateGameOverlayInviteDialog");

            s.CreateLobby = Resolve<CreateLobbyFn>(module, "SteamAPI_ISteamMatchmaking_CreateLobby");
            s.JoinLobby = Resolve<JoinLobbyFn>(module, "SteamAPI_ISteamMatchmaking_JoinLobby");
            s.LeaveLobby = Resolve<LeaveLobbyFn>(module, "SteamAPI_ISteamMatchmaking_LeaveLobby");
            s.SetLobbyData = Resolve<SetLobbyDataFn>(module, "SteamAPI_ISteamMatchmaking_SetLobbyData");
            s.SetLobbyMemberData = Resolve<SetLobbyMemberDataFn>(module, "SteamAPI_ISteamMatchmaking_SetLobbyMemberData");
            s.GetLobbyMemberData = Resolve<GetLobbyMemberDataFn>(module, "SteamAPI_ISteamMatchmaking_GetLobbyMemberData");
            s.GetNumLobbyMembers = Resolve<GetNumLobbyMembersFn>(module, "SteamAPI_ISteamMatchmaking_GetNumLobbyMembers");
            s.GetLobbyMemberByIndex = Resolve<GetLobbyMemberByIndexFn>(module, "SteamAPI_ISteamMatchmaking_GetLobbyMemberByIndex");
            s.GetLobbyOwner = Resolve<GetLobbyOwnerFn>(module, "SteamAPI_ISteamMatchmaking_GetLobbyOwner");

            s.GetLaunchCommandLine = Resolve<GetLaunchCommandLineFn>(module, "SteamAPI_ISteamApps_GetLaunchCommandLine");
            s.GetLaunchQueryParam = Resolve<GetLaunchQueryParamFn>(module, "SteamAPI_ISteamApps_GetLaunchQueryParam");

            s.SendMessageToUser = Resolve<SendMessageToUserFn>(module, "SteamAPI_ISteamNetworkingMessages_SendMessageToUser");
            s.ReceiveMessagesOnChannel = Resolve<ReceiveMessagesOnChannelFn>(module, "SteamAPI_ISteamNetworkingMessages_ReceiveMessagesOnChannel");
            s.AcceptSessionWithUser = Resolve<AcceptSessionWithUserFn>(module, "SteamAPI_ISteamNetworkingMessages_AcceptSessionWithUser");
            s.CloseSessionWithUser = Resolve<CloseSessionWithUserFn>(module, "SteamAPI_ISteamNetworkingMessages_CloseSessionWithUser");

            s.InitRelayNetworkAccess = Resolve<InitRelayNetworkAccessFn>(module, "SteamAPI_ISteamNetworkingUtils_InitRelayNetworkAccess");
            s.GetRelayNetworkStatus = Resolve<GetRelayNetworkStatusFn>(module, "SteamAPI_ISteamNetworkingUtils_GetRelayNetworkStatus");
            s.SetGlobalMsgSessionRequest = Resolve<SetGlobalSessionCbFn>(module, "SteamAPI_ISteamNetworkingUtils_SetGlobalCallback_MessagesSessionRequest");
            s.SetGlobalMsgSessionFailed = Resolve<SetGlobalSessionCbFn>(module, "SteamAPI_ISteamNetworkingUtils_SetGlobalCallback_MessagesSessionFailed");

            s.SetSteamId64 = Resolve<SetSteamId64Fn>(module, "SteamAPI_SteamNetworkingIdentity_SetSteamID64");
            s.GetSteamId64 = Resolve<GetSteamId64Fn>(module, "SteamAPI_SteamNetworkingIdentity_GetSteamID64");
            s.ReleaseMsg = Resolve<ReleaseMsgFn>(module, "SteamAPI_SteamNetworkingMessage_t_Release");
            return s;
        }

        public void ResolveInterfaces()
        {
            User = Resolve<GetIfaceFn>(Module, "SteamAPI_SteamUser_v023")();
            Friends = Resolve<GetIfaceFn>(Module, "SteamAPI_SteamFriends_v017")();
            Matchmaking = Resolve<GetIfaceFn>(Module, "SteamAPI_SteamMatchmaking_v009")();
            Apps = Resolve<GetIfaceFn>(Module, "SteamAPI_SteamApps_v008")();
            NetMessages = Resolve<GetIfaceFn>(Module, "SteamAPI_SteamNetworkingMessages_SteamAPI_v002")();
            NetUtils = Resolve<GetIfaceFn>(Module, "SteamAPI_SteamNetworkingUtils_SteamAPI_v004")();
            if (User == IntPtr.Zero || Friends == IntPtr.Zero || Matchmaking == IntPtr.Zero ||
                Apps == IntPtr.Zero || NetMessages == IntPtr.Zero || NetUtils == IntPtr.Zero)
                throw new InvalidOperationException("One or more Steamworks interfaces returned null.");
        }

        static void EnsureVtable()
        {
            if (sharedVtable != IntPtr.Zero) return;
            run3Delegate = OnCbRun3;
            run1Delegate = OnCbRun1;
            getSizeDelegate = OnCbGetSize;

            trampMem = VirtualAlloc(IntPtr.Zero, (UIntPtr)64, 0x3000, 0x40);
            if (trampMem == IntPtr.Zero) throw new InvalidOperationException("Failed to allocate callback trampolines.");

            // __thiscall -> __stdcall: pop eax; push ecx; push eax; mov eax, target; jmp eax (10 bytes each)
            IntPtr t0 = trampMem;
            IntPtr t1 = trampMem + 16;
            IntPtr t2 = trampMem + 32;
            WriteTrampoline(t0, Marshal.GetFunctionPointerForDelegate(run3Delegate));
            WriteTrampoline(t1, Marshal.GetFunctionPointerForDelegate(run1Delegate));
            WriteTrampoline(t2, Marshal.GetFunctionPointerForDelegate(getSizeDelegate));

            // MSVC x86 overload order:
            // vt[0] = Run(void *pvParam, bool bIOFailure, SteamAPICall_t hSteamAPICall)
            // vt[1] = Run(void *pvParam)
            // vt[2] = GetCallbackSizeBytes()
            sharedVtable = Marshal.AllocHGlobal(12);
            Marshal.WriteIntPtr(sharedVtable, 0, t0);
            Marshal.WriteIntPtr(sharedVtable, 4, t1);
            Marshal.WriteIntPtr(sharedVtable, 8, t2);
        }

        static void WriteTrampoline(IntPtr dst, IntPtr target)
        {
            byte[] code = new byte[10];
            code[0] = 0x58; // pop eax
            code[1] = 0x51; // push ecx
            code[2] = 0x50; // push eax
            code[3] = 0xB8; // mov eax, imm32
            Buffer.BlockCopy(BitConverter.GetBytes(unchecked((uint)target.ToInt32())), 0, code, 4, 4);
            code[8] = 0xFF; // jmp eax
            code[9] = 0xE0;
            Marshal.Copy(code, 0, dst, code.Length);
        }

        static void OnCbRun3(IntPtr self, IntPtr pvParam, int bIOFailure, ulong hCall)
        {
            // Unused for broadcast callbacks.
        }

        static void OnCbRun1(IntPtr self, IntPtr pvParam)
        {
            CallbackSlot slot;
            if (slots.TryGetValue(self, out slot) && slot.Handler != null)
            {
                try { slot.Handler(pvParam); }
                catch { }
            }
        }

        static int OnCbGetSize(IntPtr self)
        {
            CallbackSlot slot;
            return slots.TryGetValue(self, out slot) ? slot.SizeBytes : 0;
        }

        public CallbackSlot Register(int callbackId, int sizeBytes, Action<IntPtr> handler)
        {
            EnsureVtable();
            IntPtr mem = Marshal.AllocHGlobal(16);
            Marshal.WriteIntPtr(mem, 0, sharedVtable);
            Marshal.WriteByte(mem, 4, 0);
            Marshal.WriteInt32(mem, 8, 0);
            var slot = new CallbackSlot { NativePtr = mem, CallbackId = callbackId, SizeBytes = sizeBytes, Handler = handler };
            slots[mem] = slot;
            RegisterCallback(mem, callbackId);
            return slot;
        }

        public void Unregister(CallbackSlot slot)
        {
            if (slot == null || slot.NativePtr == IntPtr.Zero) return;
            try { UnregisterCallback(slot.NativePtr); } catch { }
            slots.Remove(slot.NativePtr);
            Marshal.FreeHGlobal(slot.NativePtr);
            slot.NativePtr = IntPtr.Zero;
        }

        public void SetGlobalSessionCallbacks(Action<IntPtr> onRequest, Action<IntPtr> onFailed)
        {
            sessionReqDelegate = p => { try { onRequest(p); } catch { } };
            sessionFailDelegate = p => { try { onFailed(p); } catch { } };
            SetGlobalMsgSessionRequest(NetUtils, Marshal.GetFunctionPointerForDelegate(sessionReqDelegate));
            SetGlobalMsgSessionFailed(NetUtils, Marshal.GetFunctionPointerForDelegate(sessionFailDelegate));
        }

        public static string PtrToUtf8(IntPtr p)
        {
            if (p == IntPtr.Zero) return "";
            int len = 0;
            while (Marshal.ReadByte(p, len) != 0 && len < 512) len++;
            if (len == 0) return "";
            byte[] buf = new byte[len];
            Marshal.Copy(p, buf, 0, len);
            return Encoding.UTF8.GetString(buf);
        }

        [DllImport("kernel32.dll")] static extern IntPtr VirtualAlloc(IntPtr addr, UIntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string proc);
    }

    internal static class WinsockHook
    {
        const int AF_INET = 2;
        const int SOCK_DGRAM = 2;
        const int SOL_SOCKET = 0xFFFF;
        const int SO_BROADCAST = 0x0020;
        const uint FIONREAD = 0x4004667Fu;
        static readonly IntPtr InvalidSocket = new IntPtr(-1);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate IntPtr SocketFn(int af, int type, int protocol);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int CloseSocketFn(IntPtr s);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int BindFn(IntPtr s, IntPtr name, int namelen);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int GetSockNameFn(IntPtr s, IntPtr name, ref int namelen);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int SetSockOptFn(IntPtr s, int level, int optname, IntPtr optval, int optlen);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int SendToFn(IntPtr s, IntPtr buf, int len, int flags, IntPtr to, int tolen);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int RecvFromFn(IntPtr s, IntPtr buf, int len, int flags, IntPtr from, IntPtr fromlen);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int SelectFn(int nfds, IntPtr readfds, IntPtr writefds, IntPtr exceptfds, IntPtr timeout);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int IoctlSocketFn(IntPtr s, uint cmd, ref uint argp);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int GetHostNameFn(IntPtr name, int namelen);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate IntPtr GetHostByNameFn(IntPtr name);

        static SocketFn origSocket, hookSocket;
        static CloseSocketFn origClose, hookClose;
        static BindFn origBind, hookBind;
        static GetSockNameFn origGetSockName, hookGetSockName;
        static SetSockOptFn origSetSockOpt, hookSetSockOpt;
        static SendToFn origSendTo, hookSendTo;
        static RecvFromFn origRecvFrom, hookRecvFrom;
        static SelectFn origSelect, hookSelect;
        static IoctlSocketFn origIoctl, hookIoctl;
        static GetHostNameFn origGetHostName, hookGetHostName;
        static GetHostByNameFn origGetHostByName, hookGetHostByName;

        static VirtualLanRouter router;
        static string localHostname = "";
        static IntPtr fakeHostent;
        static bool installed;

        public static int Install(VirtualLanRouter lanRouter, out string error)
        {
            error = null;
            if (installed) return 11;
            router = lanRouter;
            int count = 0;
            try
            {
                EnsureFakeHostent();
                hookSocket = SocketHook;
                hookClose = CloseHook;
                hookBind = BindHook;
                hookGetSockName = GetSockNameHook;
                hookSetSockOpt = SetSockOptHook;
                hookSendTo = SendToHook;
                hookRecvFrom = RecvFromHook;
                hookSelect = SelectHook;
                hookIoctl = IoctlHook;
                hookGetHostName = GetHostNameHook;
                hookGetHostByName = GetHostByNameHook;

                if (HookEntry("socket", 23, hookSocket, out origSocket)) count++;
                if (HookEntry("closesocket", 3, hookClose, out origClose)) count++;
                if (HookEntry("bind", 2, hookBind, out origBind)) count++;
                if (HookEntry("getsockname", 6, hookGetSockName, out origGetSockName)) count++;
                if (HookEntry("setsockopt", 21, hookSetSockOpt, out origSetSockOpt)) count++;
                if (HookEntry("sendto", 20, hookSendTo, out origSendTo)) count++;
                if (HookEntry("recvfrom", 17, hookRecvFrom, out origRecvFrom)) count++;
                if (HookEntry("select", 18, hookSelect, out origSelect)) count++;
                if (HookEntry("ioctlsocket", 10, hookIoctl, out origIoctl)) count++;
                if (HookEntry("gethostname", 57, hookGetHostName, out origGetHostName)) count++;
                if (HookEntry("gethostbyname", 52, hookGetHostByName, out origGetHostByName)) count++;
                installed = count > 0;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            return count;
        }

        static void EnsureFakeHostent()
        {
            if (fakeHostent != IntPtr.Zero) return;
            // Layout inside 128-byte unmanaged block:
            // +0x00: hostent (16 bytes: h_name, h_aliases, h_addrtype, h_length, h_addr_list)
            // +0x10: aliases list [NULL] (4 bytes)
            // +0x14: addr_list [&ip, NULL] (8 bytes)
            // +0x1C: ip (4 bytes)
            // +0x20: hostname ASCII string (up to 95 bytes + NUL)
            fakeHostent = Marshal.AllocHGlobal(128);
            for (int i = 0; i < 128; i++) Marshal.WriteByte(fakeHostent, i, 0);
            Marshal.WriteIntPtr(fakeHostent, 0x00, fakeHostent + 0x20);
            Marshal.WriteIntPtr(fakeHostent, 0x04, fakeHostent + 0x10);
            Marshal.WriteInt16(fakeHostent, 0x08, (short)AF_INET);
            Marshal.WriteInt16(fakeHostent, 0x0A, 4);
            Marshal.WriteIntPtr(fakeHostent, 0x0C, fakeHostent + 0x14);
            Marshal.WriteIntPtr(fakeHostent, 0x14, fakeHostent + 0x1C);
            Marshal.WriteIntPtr(fakeHostent, 0x18, IntPtr.Zero);
        }

        static IntPtr PopulateFakeHostent(uint virtualIp, string host)
        {
            Marshal.WriteInt32(fakeHostent, 0x1C, unchecked((int)virtualIp));
            byte[] nameBytes = Encoding.ASCII.GetBytes(string.IsNullOrEmpty(host) ? "steam-p2p" : host);
            int copyLen = Math.Min(nameBytes.Length, 94);
            Marshal.Copy(nameBytes, 0, fakeHostent + 0x20, copyLen);
            Marshal.WriteByte(fakeHostent, 0x20 + copyLen, 0);
            return fakeHostent;
        }

        static IntPtr FindWs2Import(string fnName, int ordinal)
        {
            IntPtr b = Process.GetCurrentProcess().MainModule.BaseAddress;
            int pe = Marshal.ReadInt32(b, 0x3C);
            int imp = Marshal.ReadInt32(b, pe + 0x80);
            if (imp == 0) return IntPtr.Zero;
            for (int d = imp; Marshal.ReadInt32(b, d + 12) != 0; d += 20)
            {
                string dll = Marshal.PtrToStringAnsi(b + Marshal.ReadInt32(b, d + 12));
                if (!string.Equals(dll, "WS2_32.dll", StringComparison.OrdinalIgnoreCase)) continue;
                int names = Marshal.ReadInt32(b, d);
                int iat = Marshal.ReadInt32(b, d + 16);
                if (names == 0) names = iat;
                for (int k = 0; ; k++)
                {
                    int entry = Marshal.ReadInt32(b, names + k * 4);
                    if (entry == 0) break;
                    bool match = (entry & unchecked((int)0x80000000)) != 0
                        ? (entry & 0xFFFF) == ordinal
                        : string.Equals(Marshal.PtrToStringAnsi(b + entry + 2), fnName, StringComparison.Ordinal);
                    if (match) return b + iat + k * 4;
                }
            }
            return IntPtr.Zero;
        }

        static bool HookEntry<T>(string name, int ordinal, T replacement, out T original) where T : class
        {
            original = null;
            IntPtr slot = FindWs2Import(name, ordinal);
            if (slot == IntPtr.Zero) return false;
            IntPtr cur = Marshal.ReadIntPtr(slot);
            if (cur == IntPtr.Zero) return false;
            original = Marshal.GetDelegateForFunctionPointer(cur, typeof(T)) as T;
            IntPtr next = Marshal.GetFunctionPointerForDelegate(replacement as Delegate);
            uint old;
            if (!VirtualProtect(slot, (UIntPtr)4, 0x04, out old)) return false;
            Marshal.WriteIntPtr(slot, next);
            VirtualProtect(slot, (UIntPtr)4, old, out old);
            return true;
        }

        static ushort Ntohs(ushort v) { return (ushort)((v >> 8) | (v << 8)); }
        static ushort Htons(ushort v) { return (ushort)((v >> 8) | (v << 8)); }

        static ushort QueryBoundPort(IntPtr s)
        {
            if (origGetSockName == null) return 0;
            IntPtr addr = Marshal.AllocHGlobal(16);
            try
            {
                int len = 16;
                if (origGetSockName(s, addr, ref len) == 0 && len >= 4)
                    return Ntohs(unchecked((ushort)Marshal.ReadInt16(addr, 2)));
            }
            finally { Marshal.FreeHGlobal(addr); }
            return 0;
        }

        static IntPtr SocketHook(int af, int type, int protocol)
        {
            IntPtr s = origSocket(af, type, protocol);
            if (s != InvalidSocket && af == AF_INET && type == SOCK_DGRAM && router != null)
                router.RegisterSocket(s);
            return s;
        }

        static int CloseHook(IntPtr s)
        {
            if (router != null) router.UnregisterSocket(s);
            return origClose(s);
        }

        static int BindHook(IntPtr s, IntPtr name, int namelen)
        {
            bool tracked = router != null && router.IsTrackedSocket(s);
            uint origAddr = 0;
            bool rewrote = false;
            IntPtr localAddr = IntPtr.Zero;
            try
            {
                if (tracked && name != IntPtr.Zero && namelen >= 16 && Marshal.ReadInt16(name, 0) == AF_INET)
                {
                    origAddr = unchecked((uint)Marshal.ReadInt32(name, 4));
                    uint vip = router.LocalVirtualIp;
                    if (vip != 0 && origAddr == vip)
                    {
                        localAddr = Marshal.AllocHGlobal(namelen);
                        byte[] copy = new byte[namelen];
                        Marshal.Copy(name, copy, 0, namelen);
                        copy[4] = copy[5] = copy[6] = copy[7] = 0; // INADDR_ANY
                        Marshal.Copy(copy, 0, localAddr, namelen);
                        name = localAddr;
                        rewrote = true;
                    }
                }
                int res = origBind(s, name, namelen);
                if (res == 0 && tracked)
                {
                    ushort port = QueryBoundPort(s);
                    bool boundVirtual = rewrote || origAddr == 0;
                    router.OnBind(s, port, boundVirtual);
                }
                return res;
            }
            finally
            {
                if (localAddr != IntPtr.Zero) Marshal.FreeHGlobal(localAddr);
            }
        }

        static int GetSockNameHook(IntPtr s, IntPtr name, ref int namelen)
        {
            int res = origGetSockName(s, name, ref namelen);
            uint vip;
            if (res == 0 && name != IntPtr.Zero && namelen >= 8 && router != null && router.TryGetVirtualSockName(s, out vip))
            {
                if (Marshal.ReadInt16(name, 0) == AF_INET)
                    Marshal.WriteInt32(name, 4, unchecked((int)vip));
            }
            return res;
        }

        static int SetSockOptHook(IntPtr s, int level, int optname, IntPtr optval, int optlen)
        {
            if (router != null && level == SOL_SOCKET && optname == SO_BROADCAST && optval != IntPtr.Zero && optlen >= 1)
                router.OnSetBroadcast(s, Marshal.ReadByte(optval) != 0);
            return origSetSockOpt(s, level, optname, optval, optlen);
        }

        static int SendToHook(IntPtr s, IntPtr buf, int len, int flags, IntPtr to, int tolen)
        {
            if (router != null && router.IsTrackedSocket(s) && to != IntPtr.Zero && tolen >= 16 &&
                Marshal.ReadInt16(to, 0) == AF_INET && len >= 0 && buf != IntPtr.Zero)
            {
                uint dstNetIp = unchecked((uint)Marshal.ReadInt32(to, 4));
                ushort dstHostPort = Ntohs(unchecked((ushort)Marshal.ReadInt16(to, 2)));
                byte[] payload = new byte[len];
                if (len > 0) Marshal.Copy(buf, payload, 0, len);
                ushort fallbackPort = 0;
                if (VirtualLanCodec.IsBroadcastIp(dstNetIp) || VirtualLanCodec.IsVirtualIp(dstNetIp))
                    fallbackPort = QueryBoundPort(s);
                OutboundAction action = router.RouteOutbound(s, fallbackPort, dstNetIp, dstHostPort, payload, len);
                if (action == OutboundAction.Handled) return len;
            }
            return origSendTo(s, buf, len, flags, to, tolen);
        }

        static int RecvFromHook(IntPtr s, IntPtr buf, int len, int flags, IntPtr from, IntPtr fromlen)
        {
            if (router != null && router.IsTrackedSocket(s) && len >= 0 && buf != IntPtr.Zero)
            {
                SteamP2PRuntime.PumpInbound();
                uint srcIp;
                ushort srcPort;
                byte[] payload;
                if (router.TryDequeueInbound(s, out srcIp, out srcPort, out payload))
                {
                    int copyLen = Math.Min(len, payload.Length);
                    if (copyLen > 0) Marshal.Copy(payload, 0, buf, copyLen);
                    if (from != IntPtr.Zero && fromlen != IntPtr.Zero && Marshal.ReadInt32(fromlen) >= 16)
                    {
                        for (int i = 0; i < 16; i++) Marshal.WriteByte(from, i, 0);
                        Marshal.WriteInt16(from, 0, (short)AF_INET);
                        Marshal.WriteInt16(from, 2, unchecked((short)Htons(srcPort)));
                        Marshal.WriteInt32(from, 4, unchecked((int)srcIp));
                        Marshal.WriteInt32(fromlen, 16);
                    }
                    return copyLen;
                }
            }
            return origRecvFrom(s, buf, len, flags, from, fromlen);
        }

        static int SelectHook(int nfds, IntPtr readfds, IntPtr writefds, IntPtr exceptfds, IntPtr timeout)
        {
            if (router != null && readfds != IntPtr.Zero)
            {
                SteamP2PRuntime.PumpInbound();
                uint fdCount = unchecked((uint)Marshal.ReadInt32(readfds, 0));
                if (fdCount > 64) fdCount = 64;
                List<IntPtr> ready = null;
                for (uint i = 0; i < fdCount; i++)
                {
                    IntPtr sock = Marshal.ReadIntPtr(readfds, 4 + (int)i * 4);
                    if (router.HasInbound(sock))
                    {
                        if (ready == null) ready = new List<IntPtr>();
                        ready.Add(sock);
                    }
                }
                if (ready != null && ready.Count > 0)
                {
                    Marshal.WriteInt32(readfds, 0, ready.Count);
                    for (int i = 0; i < ready.Count; i++)
                        Marshal.WriteIntPtr(readfds, 4 + i * 4, ready[i]);
                    if (writefds != IntPtr.Zero) Marshal.WriteInt32(writefds, 0, 0);
                    if (exceptfds != IntPtr.Zero) Marshal.WriteInt32(exceptfds, 0, 0);
                    return ready.Count;
                }
            }
            return origSelect(nfds, readfds, writefds, exceptfds, timeout);
        }

        static int IoctlHook(IntPtr s, uint cmd, ref uint argp)
        {
            if (router != null && cmd == FIONREAD && router.IsTrackedSocket(s))
            {
                SteamP2PRuntime.PumpInbound();
                int queued = router.PeekInboundSize(s);
                if (queued > 0)
                {
                    argp = (uint)queued;
                    return 0;
                }
            }
            return origIoctl(s, cmd, ref argp);
        }

        static int GetHostNameHook(IntPtr name, int namelen)
        {
            int res = origGetHostName(name, namelen);
            if (res == 0 && name != IntPtr.Zero)
            {
                string host = Marshal.PtrToStringAnsi(name);
                if (!string.IsNullOrEmpty(host)) localHostname = host.Trim().ToLowerInvariant();
            }
            return res;
        }

        static IntPtr GetHostByNameHook(IntPtr name)
        {
            SteamP2PRuntime.TryEnsureSteam();
            uint vip = router != null ? router.LocalVirtualIp : 0;
            if (vip != 0)
            {
                string req = name != IntPtr.Zero ? (Marshal.PtrToStringAnsi(name) ?? "").Trim().ToLowerInvariant() : "";
                if (req.Length == 0 || string.Equals(req, localHostname, StringComparison.Ordinal))
                    return PopulateFakeHostent(vip, localHostname);
            }
            return origGetHostByName(name);
        }

        [DllImport("kernel32.dll")] static extern bool VirtualProtect(IntPtr addr, UIntPtr size, uint protect, out uint old);
    }

    internal static class SteamP2PRuntime
    {
        const int VK_CONTROL = 0x11;
        const int VK_SHIFT = 0x10;
        const int VK_I = 0x49;
        const int VK_H = 0x48;

        static readonly VirtualLanRouter router = new VirtualLanRouter();
        static readonly object pumpSync = new object();
        static readonly IntPtr[] recvBuf = new IntPtr[32];
        static readonly Dictionary<ulong, string> lastPeerNames = new Dictionary<ulong, string>();

        static string gameDir;
        static Game gameInfo;
        static bool enabled;
        static SteamNative steam;
        static bool steamAttempted;
        static bool steamReady;
        static bool relayReadyLogged;
        static long firstTick;
        static long lastTick;
        static ulong currentLobbyId;
        static ulong mySteamId;
        static bool prevInviteKey;
        static bool prevHostKey;
        static SteamNative.CallbackSlot cbJoinReq, cbEnter, cbData, cbChat;
        static IntPtr tempIdent;

        public static string Install(string dir, Game game)
        {
            gameDir = dir;
            gameInfo = game;
            enabled = true;
            router.SendToPeer = SendWireToPeer;
            router.OnLanPortChanged = PublishLocalLanPort;
            string err;
            int hooked = WinsockHook.Install(router, out err);
            string msg = err == null
                ? "steam p2p: WS2_32 IAT hooked (" + hooked + "/11)\r\n"
                : "steam p2p: WS2_32 hook error (" + hooked + "/11): " + err + "\r\n";
            Log(msg);
            return err;
        }

        static void Log(string line)
        {
            if (string.IsNullOrEmpty(gameDir)) return;
            try { File.AppendAllText(Path.Combine(gameDir, Game.Log), line); } catch { }
        }

        public static void Tick()
        {
            if (!enabled) return;
            long now = Stopwatch.GetTimestamp();
            if (firstTick == 0) firstTick = now;
            if (lastTick != 0 && (now - lastTick) * 1000 / Stopwatch.Frequency < 16) return;
            lastTick = now;

            try
            {
                TryEnsureSteam();
                if (!steamReady) return;
                steam.RunCallbacks();
                PumpInbound();
                CheckRelayStatus();
                PollHotkeys();
            }
            catch (Exception ex)
            {
                if (!relayReadyLogged)
                {
                    relayReadyLogged = true;
                    Log("steam p2p: tick error: " + ex.Message + "\r\n");
                }
            }
        }

        internal static void TryEnsureSteam()
        {
            if (!enabled || steamReady) return;
            IntPtr mod = GetModuleHandle("steam_api.dll");
            bool gameInitialized = false;
            if (mod != IntPtr.Zero)
            {
                try
                {
                    var getHUser = (SteamNative.GetHSteamUserFn)Marshal.GetDelegateForFunctionPointer(
                        GetProcAddress(mod, "SteamAPI_GetHSteamUser"), typeof(SteamNative.GetHSteamUserFn));
                    gameInitialized = getHUser() != 0;
                }
                catch { }
            }

            if (!gameInitialized)
            {
                if (steamAttempted) return;
                long elapsedMs = firstTick == 0 ? 0 : (Stopwatch.GetTimestamp() - firstTick) * 1000 / Stopwatch.Frequency;
                if (elapsedMs < 3000) return;
                steamAttempted = true;
                try
                {
                    Environment.SetEnvironmentVariable("SteamAppId", gameInfo.SteamId);
                    Environment.SetEnvironmentVariable("SteamGameId", gameInfo.SteamId);
                    string dllPath = Path.Combine(gameDir, "steam_api.dll");
                    if (mod == IntPtr.Zero) mod = LoadLibrary(dllPath);
                    if (mod == IntPtr.Zero)
                    {
                        Log("steam p2p: failed to load " + dllPath + "\r\n");
                        return;
                    }
                    steam = SteamNative.Attach(mod);
                    IntPtr errBuf = Marshal.AllocHGlobal(1024);
                    try
                    {
                        for (int i = 0; i < 1024; i++) Marshal.WriteByte(errBuf, i, 0);
                        int res = steam.InitFlat(errBuf);
                        if (res != 0)
                        {
                            Log("steam p2p: SteamAPI_InitFlat failed (" + res + "): " + SteamNative.PtrToUtf8(errBuf) + "\r\n");
                            return;
                        }
                    }
                    finally { Marshal.FreeHGlobal(errBuf); }
                }
                catch (Exception ex)
                {
                    Log("steam p2p: init exception: " + ex.Message + "\r\n");
                    return;
                }
            }
            else if (steam == null)
            {
                steamAttempted = true;
                steam = SteamNative.Attach(mod);
            }

            try
            {
                steam.ResolveInterfaces();
                mySteamId = steam.GetSteamId(steam.User);
                uint vip = VirtualLanCodec.SteamIdToVirtualIp(mySteamId);
                router.LocalSteamId = mySteamId;
                router.LocalVirtualIp = vip;
                tempIdent = Marshal.AllocHGlobal(136);

                steam.InitRelayNetworkAccess(steam.NetUtils);
                steam.SetGlobalSessionCallbacks(OnSessionRequest, OnSessionFailed);
                cbJoinReq = steam.Register(SteamNative.CbGameLobbyJoinRequested, 16, OnGameLobbyJoinRequested);
                cbEnter = steam.Register(SteamNative.CbLobbyEnter, 24, OnLobbyEnter);
                cbData = steam.Register(SteamNative.CbLobbyDataUpdate, 24, OnLobbyDataUpdate);
                cbChat = steam.Register(SteamNative.CbLobbyChatUpdate, 32, OnLobbyChatUpdate);

                AppDomain.CurrentDomain.ProcessExit += delegate { Shutdown(); };
                steamReady = true;
                Log("steam p2p: initialized SteamID=" + mySteamId + " virtualIP=" + VirtualLanCodec.FormatIp(vip) + "\r\n");

                ulong joinLobbyId = DetectConnectLobby();
                if (joinLobbyId != 0)
                {
                    Log("steam p2p: joining launch lobby " + joinLobbyId + "\r\n");
                    steam.JoinLobby(steam.Matchmaking, joinLobbyId);
                }
                else
                {
                    steam.CreateLobby(steam.Matchmaking, SteamNative.LobbyTypeFriendsOnly, 8);
                }
            }
            catch (Exception ex)
            {
                steamReady = false;
                Log("steam p2p: attach failed: " + ex.Message + "\r\n");
            }
        }

        static ulong DetectConnectLobby()
        {
            ulong id = VirtualLanCodec.ParseConnectLobbyArg(Environment.CommandLine);
            if (id != 0) return id;
            IntPtr buf = Marshal.AllocHGlobal(512);
            try
            {
                for (int i = 0; i < 512; i++) Marshal.WriteByte(buf, i, 0);
                if (steam.GetLaunchCommandLine(steam.Apps, buf, 512) > 0)
                {
                    id = VirtualLanCodec.ParseConnectLobbyArg(SteamNative.PtrToUtf8(buf));
                    if (id != 0) return id;
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            string param = SteamNative.PtrToUtf8(steam.GetLaunchQueryParam(steam.Apps, "connect_lobby"));
            return VirtualLanCodec.ParseConnectLobbyArg(param);
        }

        static void CheckRelayStatus()
        {
            if (relayReadyLogged || steam == null) return;
            IntPtr details = Marshal.AllocHGlobal(272);
            try
            {
                for (int i = 0; i < 272; i++) Marshal.WriteByte(details, i, 0);
                int avail = steam.GetRelayNetworkStatus(steam.NetUtils, details);
                if (avail == 100)
                {
                    relayReadyLogged = true;
                    string msg = SteamNative.PtrToUtf8(details + 16);
                    Log("steam p2p: SDR relay ready (avail=100) " + msg + "\r\n");
                }
            }
            finally { Marshal.FreeHGlobal(details); }
        }

        static void PollHotkeys()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return;
            uint fgPid;
            GetWindowThreadProcessId(fg, out fgPid);
            if (fgPid != (uint)Process.GetCurrentProcess().Id) return;

            bool ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
            bool shift = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
            bool inv = ctrl && shift && (GetAsyncKeyState(VK_I) & 0x8000) != 0;
            bool host = ctrl && shift && (GetAsyncKeyState(VK_H) & 0x8000) != 0;

            if (inv && !prevInviteKey && currentLobbyId != 0)
            {
                steam.ActivateInviteDialog(steam.Friends, currentLobbyId);
                Log("steam p2p: opened invite dialog for lobby " + currentLobbyId + "\r\n");
            }
            if (host && !prevHostKey)
            {
                LeaveCurrentLobby();
                steam.CreateLobby(steam.Matchmaking, SteamNative.LobbyTypeFriendsOnly, 8);
                Log("steam p2p: re-hosting new Friends-Only lobby\r\n");
            }
            prevInviteKey = inv;
            prevHostKey = host;
        }

        static void SendWireToPeer(ulong peerSteamId, byte[] wire, int length)
        {
            if (!steamReady || steam == null || tempIdent == IntPtr.Zero) return;
            GCHandle pin = GCHandle.Alloc(wire, GCHandleType.Pinned);
            try
            {
                lock (pumpSync)
                {
                    for (int i = 0; i < 136; i++) Marshal.WriteByte(tempIdent, i, 0);
                    steam.SetSteamId64(tempIdent, peerSteamId);
                    steam.SendMessageToUser(steam.NetMessages, tempIdent, pin.AddrOfPinnedObject(), (uint)length,
                                            VirtualLanCodec.SendFlags, VirtualLanCodec.SteamChannel);
                }
            }
            finally { pin.Free(); }
        }

        public static void PumpInbound()
        {
            if (!steamReady || steam == null) return;
            if (!System.Threading.Monitor.TryEnter(pumpSync)) return;
            try
            {
                int n = steam.ReceiveMessagesOnChannel(steam.NetMessages, VirtualLanCodec.SteamChannel, recvBuf, recvBuf.Length);
                for (int i = 0; i < n; i++)
                {
                    IntPtr msg = recvBuf[i];
                    if (msg == IntPtr.Zero) continue;
                    try
                    {
                        IntPtr pData = Marshal.ReadIntPtr(msg, SteamNative.MsgDataOffset);
                        int cbSize = Marshal.ReadInt32(msg, SteamNative.MsgSizeOffset);
                        ulong sender = steam.GetSteamId64(msg + SteamNative.MsgIdentityOffset);
                        if (pData != IntPtr.Zero && cbSize >= VirtualLanCodec.HeaderSize && cbSize <= 65536)
                        {
                            byte[] copy = new byte[cbSize];
                            Marshal.Copy(pData, copy, 0, cbSize);
                            router.DeliverInbound(sender, copy, cbSize);
                        }
                    }
                    finally
                    {
                        steam.ReleaseMsg(msg);
                    }
                }
            }
            finally { System.Threading.Monitor.Exit(pumpSync); }
        }

        static void PublishLocalLanPort(ushort port)
        {
            if (!steamReady || currentLobbyId == 0) return;
            try
            {
                ushort report = port != 0 ? port : VirtualLanCodec.LanPortMin;
                steam.SetLobbyMemberData(steam.Matchmaking, currentLobbyId, "lanport", report.ToString());
            }
            catch { }
        }

        static void OnGameLobbyJoinRequested(IntPtr pvParam)
        {
            ulong lobbyId = unchecked((ulong)Marshal.ReadInt64(pvParam, 0));
            if (lobbyId == 0 || lobbyId == currentLobbyId) return;
            Log("steam p2p: invite accepted for lobby " + lobbyId + "\r\n");
            LeaveCurrentLobby();
            steam.JoinLobby(steam.Matchmaking, lobbyId);
        }

        static void OnLobbyEnter(IntPtr pvParam)
        {
            ulong lobbyId = unchecked((ulong)Marshal.ReadInt64(pvParam, 0));
            uint response = unchecked((uint)Marshal.ReadInt32(pvParam, 16));
            if (response != SteamNative.LobbyEnterSuccess || lobbyId == 0)
            {
                Log("steam p2p: failed to enter lobby " + lobbyId + " response=" + response + "\r\n");
                return;
            }
            currentLobbyId = lobbyId;
            ulong owner = steam.GetLobbyOwner(steam.Matchmaking, lobbyId);
            bool isOwner = owner == mySteamId;
            if (isOwner)
            {
                steam.SetLobbyData(steam.Matchmaking, lobbyId, "sage_p2p", "1");
                steam.SetLobbyData(steam.Matchmaking, lobbyId, "game", gameInfo.Id);
            }
            steam.SetLobbyMemberData(steam.Matchmaking, lobbyId, "vip", VirtualLanCodec.FormatIp(router.LocalVirtualIp));
            steam.SetLobbyMemberData(steam.Matchmaking, lobbyId, "game", gameInfo.Id);
            steam.SetLobbyMemberData(steam.Matchmaking, lobbyId, "lanport", VirtualLanCodec.LanPortMin.ToString());

            steam.SetRichPresence(steam.Friends, "connect", "+connect_lobby " + lobbyId);
            steam.SetRichPresence(steam.Friends, "status", "In Network/LAN (Steam P2P)");
            steam.SetRichPresence(steam.Friends, "steam_player_group", lobbyId.ToString());

            int count = RebuildPeers();
            Log("steam p2p: entered lobby " + lobbyId + " (owner=" + isOwner.ToString().ToLowerInvariant() + ", members=" + count + ")\r\n");
        }

        static void OnLobbyDataUpdate(IntPtr pvParam)
        {
            ulong lobbyId = unchecked((ulong)Marshal.ReadInt64(pvParam, 0));
            if (lobbyId != currentLobbyId || currentLobbyId == 0) return;
            RebuildPeers();
        }

        static void OnLobbyChatUpdate(IntPtr pvParam)
        {
            ulong lobbyId = unchecked((ulong)Marshal.ReadInt64(pvParam, 0));
            if (lobbyId != currentLobbyId || currentLobbyId == 0) return;
            RebuildPeers();
        }

        static int RebuildPeers()
        {
            if (currentLobbyId == 0) return 0;
            int count = steam.GetNumLobbyMembers(steam.Matchmaking, currentLobbyId);
            var peers = new List<PeerInfo>();
            var usedIps = new HashSet<uint>();
            var currentIds = new HashSet<ulong>();

            for (int i = 0; i < count; i++)
            {
                ulong sid = steam.GetLobbyMemberByIndex(steam.Matchmaking, currentLobbyId, i);
                if (sid == 0) continue;
                currentIds.Add(sid);
                string vipStr = SteamNative.PtrToUtf8(steam.GetLobbyMemberData(steam.Matchmaking, currentLobbyId, sid, "vip"));
                uint vip;
                if (!VirtualLanCodec.TryParseVirtualIp(vipStr, out vip))
                    vip = VirtualLanCodec.SteamIdToVirtualIp(sid);
                vip = VirtualLanCodec.ResolveCollision(vip, usedIps);
                usedIps.Add(vip);

                string portStr = SteamNative.PtrToUtf8(steam.GetLobbyMemberData(steam.Matchmaking, currentLobbyId, sid, "lanport"));
                ushort lanPort;
                if (!ushort.TryParse(portStr, out lanPort) || lanPort < VirtualLanCodec.LanPortMin || lanPort > VirtualLanCodec.LanPortMax)
                    lanPort = VirtualLanCodec.LanPortMin;

                string name = sid == mySteamId
                    ? SteamNative.PtrToUtf8(steam.GetPersonaName(steam.Friends))
                    : SteamNative.PtrToUtf8(steam.GetFriendPersonaName(steam.Friends, sid));

                peers.Add(new PeerInfo { SteamId = sid, VirtualIp = vip, LanPort = lanPort, Name = name });
                if (sid != mySteamId && !lastPeerNames.ContainsKey(sid))
                {
                    lastPeerNames[sid] = name;
                    Log("steam p2p: peer joined " + name + " (" + sid + ") -> " + VirtualLanCodec.FormatIp(vip) + ":" + lanPort + "\r\n");
                }
            }

            var departed = new List<ulong>();
            foreach (var kv in lastPeerNames)
                if (!currentIds.Contains(kv.Key)) departed.Add(kv.Key);
            foreach (ulong oldId in departed)
            {
                Log("steam p2p: peer left " + lastPeerNames[oldId] + " (" + oldId + ")\r\n");
                lastPeerNames.Remove(oldId);
                CloseSession(oldId);
            }

            router.UpdatePeers(peers);
            steam.SetRichPresence(steam.Friends, "steam_player_group_size", Math.Max(1, count).ToString());
            return count;
        }

        static void CloseSession(ulong peerSteamId)
        {
            if (!steamReady || steam == null || tempIdent == IntPtr.Zero) return;
            lock (pumpSync)
            {
                for (int i = 0; i < 136; i++) Marshal.WriteByte(tempIdent, i, 0);
                steam.SetSteamId64(tempIdent, peerSteamId);
                steam.CloseSessionWithUser(steam.NetMessages, tempIdent);
            }
        }

        static void LeaveCurrentLobby()
        {
            if (!steamReady || currentLobbyId == 0) return;
            ulong oldLobby = currentLobbyId;
            currentLobbyId = 0;
            foreach (ulong sid in lastPeerNames.Keys) CloseSession(sid);
            lastPeerNames.Clear();
            router.UpdatePeers(null);
            try { steam.LeaveLobby(steam.Matchmaking, oldLobby); } catch { }
            try { steam.ClearRichPresence(steam.Friends); } catch { }
        }

        static void OnSessionRequest(IntPtr pInfo)
        {
            if (!steamReady || pInfo == IntPtr.Zero) return;
            ulong remote = steam.GetSteamId64(pInfo);
            if (remote != 0 && router.IsPeer(remote))
            {
                steam.AcceptSessionWithUser(steam.NetMessages, pInfo);
            }
        }

        static void OnSessionFailed(IntPtr pInfo)
        {
            if (!steamReady || pInfo == IntPtr.Zero) return;
            ulong remote = steam.GetSteamId64(pInfo);
            Log("steam p2p: SDR session failed for " + remote + ", resetting\r\n");
            if (remote != 0) steam.CloseSessionWithUser(steam.NetMessages, pInfo);
        }

        static void Shutdown()
        {
            try
            {
                LeaveCurrentLobby();
                if (steam != null)
                {
                    steam.Unregister(cbJoinReq);
                    steam.Unregister(cbEnter);
                    steam.Unregister(cbData);
                    steam.Unregister(cbChat);
                }
            }
            catch { }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr LoadLibrary(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string proc);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
    }
}
