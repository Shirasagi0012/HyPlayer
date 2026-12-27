#if HYPLAYER_LINUX
#nullable enable
using System;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace HyPlayer.Platform.SystemServices.Linux.DesktopWidget;

internal static unsafe partial class LinuxMemfdInterop
{
    private const uint MfdCloexec = 1u;
    private const int ProtReadWrite = 0x1 | 0x2;
    private const int MapShared = 0x01;
    private const int SolSocket = 1;
    private const int ScmRights = 1;
    private const int MsgNoSignal = 0x4000;
    private static readonly nint MapFailed = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct IoVec
    {
        public nint Base;
        public nuint Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsgHdr
    {
        public nint Name;
        public uint NameLen;
        public nint Iov;
        public nuint IovLen;
        public nint Control;
        public nuint ControlLen;
        public int Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CmsgHdr
    {
        public nuint Len;
        public int Level;
        public int Type;
    }

    [LibraryImport("libc", EntryPoint = "geteuid")]
    private static partial uint NativeGetEuid();

    [LibraryImport("libc", EntryPoint = "memfd_create", SetLastError = true)]
    private static partial int NativeMemfdCreate(byte* name, uint flags);

    [LibraryImport("libc", EntryPoint = "ftruncate", SetLastError = true)]
    private static partial int NativeFtruncate(int fd, long length);

    [LibraryImport("libc", EntryPoint = "mmap", SetLastError = true)]
    private static partial nint NativeMmap(nint addr, nuint length, int prot, int flags, int fd, long offset);

    [LibraryImport("libc", EntryPoint = "munmap", SetLastError = true)]
    private static partial int NativeMunmap(nint addr, nuint length);

    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    private static partial int NativeClose(int fd);

    [LibraryImport("libc", EntryPoint = "sendmsg", SetLastError = true)]
    private static partial nint NativeSendMsg(int sockfd, MsgHdr* msg, int flags);

    public static uint GetEffectiveUid() => NativeGetEuid();

    public static int CreateMemfd(long byteLength)
    {
        ReadOnlySpan<byte> name = "hyplayer-widget\0"u8;
        int fd;
        fixed (byte* namePtr = name)
        {
            fd = NativeMemfdCreate(namePtr, MfdCloexec);
        }

        if (fd < 0)
            return -1;

        if (NativeFtruncate(fd, byteLength) != 0)
        {
            NativeClose(fd);
            return -1;
        }

        return fd;
    }

    public static nint MapReadWrite(int fd, nuint byteLength)
    {
        var ptr = NativeMmap(0, byteLength, ProtReadWrite, MapShared, fd, 0);
        return ptr == MapFailed ? 0 : ptr;
    }

    public static void Unmap(nint ptr, nuint byteLength)
    {
        if (ptr != 0 && byteLength > 0)
            NativeMunmap(ptr, byteLength);
    }

    public static void CloseFd(int fd)
    {
        if (fd >= 0)
            NativeClose(fd);
    }

    public static bool SendPacketWithFd<TPacket>(Socket socket, in TPacket packet, int fdToSend)
        where TPacket : unmanaged
    {
        var handle = socket.SafeHandle;
        var addedRef = false;
        try
        {
            handle.DangerousAddRef(ref addedRef);
            var sockfd = (int)handle.DangerousGetHandle();

            var copy = packet;
            var iov = new IoVec
            {
                Base = (nint)(&copy),
                Length = (nuint)sizeof(TPacket)
            };

            var cmsgHeaderSize = sizeof(CmsgHdr);
            var align = sizeof(nuint);
            var cmsgLen = cmsgHeaderSize + sizeof(int);
            var cmsgSpace = (cmsgLen + align - 1) & ~(align - 1);
            var controlBuf = stackalloc byte[cmsgSpace];
            for (var i = 0; i < cmsgSpace; i++)
                controlBuf[i] = 0;

            var cmsg = (CmsgHdr*)controlBuf;
            cmsg->Len = (nuint)cmsgLen;
            cmsg->Level = SolSocket;
            cmsg->Type = ScmRights;
            *(int*)(controlBuf + cmsgHeaderSize) = fdToSend;

            var msg = new MsgHdr
            {
                Name = 0,
                NameLen = 0,
                Iov = (nint)(&iov),
                IovLen = 1,
                Control = (nint)controlBuf,
                ControlLen = (nuint)cmsgSpace,
                Flags = 0
            };

            var sent = NativeSendMsg(sockfd, &msg, MsgNoSignal);
            return sent == sizeof(TPacket);
        }
        finally
        {
            if (addedRef)
                handle.DangerousRelease();
        }
    }

    public static bool SendPacket<TPacket>(Socket socket, in TPacket packet)
        where TPacket : unmanaged
    {
        var copy = packet;
        var span = new ReadOnlySpan<byte>(&copy, sizeof(TPacket));
        var offset = 0;
        while (offset < span.Length)
        {
            var sent = socket.Send(span[offset..], SocketFlags.None);
            if (sent <= 0)
                return false;
            offset += sent;
        }

        return true;
    }
}

/// <summary>
/// Double-buffered BGRA8888 Linux memfd shared-memory frame surface.
/// </summary>
internal sealed class LinuxMemfdDoubleBuffer : IDisposable
{
    public const int SlotCount = 2;

    private int _fd;
    private nint _baseAddress;
    private nuint _totalBytes;
    private bool _disposed;

    private LinuxMemfdDoubleBuffer(
        int fd,
        nint baseAddress,
        nuint totalBytes,
        int pixelWidth,
        int pixelHeight,
        int stride,
        uint generation)
    {
        _fd = fd;
        _baseAddress = baseAddress;
        _totalBytes = totalBytes;
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        Stride = stride;
        FrameBytes = checked(stride * pixelHeight);
        Generation = generation;
    }

    public int Fd => _fd;
    public int PixelWidth { get; }
    public int PixelHeight { get; }
    public int Stride { get; }
    public int FrameBytes { get; }
    public uint Generation { get; }

    public static LinuxMemfdDoubleBuffer? TryCreate(int pixelWidth, int pixelHeight, uint generation)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0)
            return null;

        var stride = checked(pixelWidth * 4);
        var frameBytes = checked((long)stride * pixelHeight);
        var totalBytes = checked(frameBytes * SlotCount);
        var fd = LinuxMemfdInterop.CreateMemfd(totalBytes);
        if (fd < 0)
            return null;

        var ptr = LinuxMemfdInterop.MapReadWrite(fd, (nuint)totalBytes);
        if (ptr == 0)
        {
            LinuxMemfdInterop.CloseFd(fd);
            return null;
        }

        return new LinuxMemfdDoubleBuffer(fd, ptr, (nuint)totalBytes, pixelWidth, pixelHeight, stride, generation);
    }

    public IntPtr GetSlotPointer(int slotIndex)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)slotIndex >= SlotCount)
            throw new ArgumentOutOfRangeException(nameof(slotIndex));
        return (IntPtr)(_baseAddress + (nint)FrameBytes * slotIndex);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        LinuxMemfdInterop.Unmap(_baseAddress, _totalBytes);
        _baseAddress = 0;
        _totalBytes = 0;
        LinuxMemfdInterop.CloseFd(_fd);
        _fd = -1;
    }
}
#endif
