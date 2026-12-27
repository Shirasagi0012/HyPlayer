#include "hyplayer_canvas_item.h"

#include <QImage>
#include <QQuickWindow>
#include <QSGSimpleTextureNode>

#include <algorithm>
#include <cerrno>
#include <cmath>
#include <cstring>
#include <sys/mman.h>
#include <sys/socket.h>
#include <sys/un.h>
#include <unistd.h>

namespace {

constexpr uint32_t kMagic = 0x57594831u; // "1HYW"
constexpr uint32_t kVersion = 1u;
constexpr uint32_t kMsgBufferAllocated = 1u;
constexpr uint32_t kMsgFrameReady = 2u;

constexpr uint32_t kConfigFlagVisible = 1u << 0;
constexpr uint32_t kConfigFlagBoundless = 1u << 1;
constexpr uint32_t kConfigFlagShowLyrics = 1u << 2;

constexpr uint32_t kFrameFlagBrightTheme = 1u << 0;

#pragma pack(push, 1)
struct WidgetConfigPacket {
    uint32_t magic;
    uint32_t version;
    uint32_t pixelWidth;
    uint32_t pixelHeight;
    float dpi;
    float lyricOffsetX;
    float lyricWidth;
    uint32_t flags;
};

struct WidgetServerPacket {
    uint32_t magic;
    uint32_t type;
    uint32_t field1;
    uint32_t field2;
    uint32_t field3;
    uint32_t field4;
};
#pragma pack(pop)

static_assert(sizeof(WidgetConfigPacket) == 32);
static_assert(sizeof(WidgetServerPacket) == 24);

} // namespace

HyPlayerCanvasItem::HyPlayerCanvasItem(QQuickItem *parent)
    : QQuickItem(parent)
{
    setFlag(ItemHasContents, true);

    m_reconnectTimer.setInterval(1500);
    m_reconnectTimer.setSingleShot(false);
    connect(&m_reconnectTimer, &QTimer::timeout, this, &HyPlayerCanvasItem::tryConnect);

    m_configDebounceTimer.setInterval(60);
    m_configDebounceTimer.setSingleShot(true);
    connect(&m_configDebounceTimer, &QTimer::timeout, this, &HyPlayerCanvasItem::sendConfigNow);

    tryConnect();
    if (!m_connected) {
        m_reconnectTimer.start();
    }
}

HyPlayerCanvasItem::~HyPlayerCanvasItem()
{
    disconnectSocket();
    QMutexLocker locker(&m_frameMutex);
    unmapSharedBufferLocked();
}

void HyPlayerCanvasItem::setLyricOffsetX(qreal value)
{
    if (qFuzzyCompare(m_lyricOffsetX, value))
        return;
    m_lyricOffsetX = value;
    emit lyricOffsetXChanged();
    scheduleConfigSend();
}

void HyPlayerCanvasItem::setLyricWidth(qreal value)
{
    if (qFuzzyCompare(m_lyricWidth, value))
        return;
    m_lyricWidth = value;
    emit lyricWidthChanged();
    scheduleConfigSend();
}

void HyPlayerCanvasItem::setBoundlessMode(bool value)
{
    if (m_boundlessMode == value)
        return;
    m_boundlessMode = value;
    emit boundlessModeChanged();
    scheduleConfigSend();
}

void HyPlayerCanvasItem::setShowLyrics(bool value)
{
    if (m_showLyrics == value)
        return;
    m_showLyrics = value;
    emit showLyricsChanged();
    scheduleConfigSend();
}

void HyPlayerCanvasItem::setActive(bool value)
{
    if (m_active == value)
        return;
    m_active = value;
    emit activeChanged();
    scheduleConfigSend();
}

void HyPlayerCanvasItem::geometryChange(const QRectF &newGeometry, const QRectF &oldGeometry)
{
    QQuickItem::geometryChange(newGeometry, oldGeometry);
    if (newGeometry.size() != oldGeometry.size()) {
        scheduleConfigSend();
        update();
    }
}

void HyPlayerCanvasItem::itemChange(ItemChange change, const ItemChangeData &value)
{
    QQuickItem::itemChange(change, value);
    if (change == ItemSceneChange) {
        if (value.window) {
            connect(value.window, &QQuickWindow::visibleChanged, this, [this]() {
                scheduleConfigSend();
            }, Qt::UniqueConnection);
            connect(value.window, &QQuickWindow::screenChanged, this, [this]() {
                scheduleConfigSend();
            }, Qt::UniqueConnection);
        }
        scheduleConfigSend();
    } else if (change == ItemVisibleHasChanged) {
        scheduleConfigSend();
    }
}

QString HyPlayerCanvasItem::resolveSocketPath() const
{
    const QString runtimeDir = qEnvironmentVariable("XDG_RUNTIME_DIR");
    if (!runtimeDir.isEmpty()) {
        return runtimeDir + QStringLiteral("/hyplayer-widget.sock");
    }
    return QStringLiteral("/tmp/hyplayer-widget-%1.sock").arg(static_cast<qulonglong>(::geteuid()));
}

void HyPlayerCanvasItem::tryConnect()
{
    if (m_socketFd >= 0)
        return;

    const QByteArray pathBytes = resolveSocketPath().toUtf8();
    struct sockaddr_un addr {};
    if (pathBytes.size() >= static_cast<qsizetype>(sizeof(addr.sun_path)))
        return;

    const int fd = ::socket(AF_UNIX, SOCK_STREAM | SOCK_NONBLOCK | SOCK_CLOEXEC, 0);
    if (fd < 0)
        return;

    addr.sun_family = AF_UNIX;
    std::memcpy(addr.sun_path, pathBytes.constData(), static_cast<size_t>(pathBytes.size()));

    if (::connect(fd, reinterpret_cast<struct sockaddr *>(&addr), sizeof(addr)) != 0) {
        if (errno != EINPROGRESS) {
            ::close(fd);
            return;
        }
    }

    m_socketFd = fd;
    m_recvOffset = 0;
    m_readNotifier = new QSocketNotifier(m_socketFd, QSocketNotifier::Read, this);
    connect(m_readNotifier, &QSocketNotifier::activated, this, &HyPlayerCanvasItem::onSocketReadable);

    m_reconnectTimer.stop();
    if (!m_connected) {
        m_connected = true;
        emit connectedChanged();
    }

    sendConfigNow();
}

void HyPlayerCanvasItem::disconnectSocket()
{
    if (m_readNotifier) {
        m_readNotifier->setEnabled(false);
        m_readNotifier->deleteLater();
        m_readNotifier = nullptr;
    }

    if (m_socketFd >= 0) {
        ::close(m_socketFd);
        m_socketFd = -1;
    }

    m_recvOffset = 0;

    {
        QMutexLocker locker(&m_frameMutex);
        unmapSharedBufferLocked();
        m_frameSerial++;
    }

    if (m_hasFrame) {
        m_hasFrame = false;
        emit hasFrameChanged();
    }
    if (m_connected) {
        m_connected = false;
        emit connectedChanged();
    }

    update();
    if (!m_reconnectTimer.isActive()) {
        m_reconnectTimer.start();
    }
}

void HyPlayerCanvasItem::scheduleConfigSend()
{
    if (m_socketFd < 0)
        return;
    m_configDebounceTimer.start();
}

void HyPlayerCanvasItem::sendConfigNow()
{
    if (m_socketFd < 0)
        return;

    const qreal dpr = window() ? std::max<qreal>(0.5, window()->effectiveDevicePixelRatio()) : 1.0;
    const bool effectivelyVisible = m_active && isVisible() && (!window() || window()->isVisible());

    const uint32_t pixelW = width() > 0 ? static_cast<uint32_t>(std::lround(width() * dpr)) : 0u;
    const uint32_t pixelH = height() > 0 ? static_cast<uint32_t>(std::lround(height() * dpr)) : 0u;

    uint32_t flags = 0;
    if (effectivelyVisible) flags |= kConfigFlagVisible;
    if (m_boundlessMode) flags |= kConfigFlagBoundless;
    if (m_showLyrics) flags |= kConfigFlagShowLyrics;

    WidgetConfigPacket packet {};
    packet.magic = kMagic;
    packet.version = kVersion;
    packet.pixelWidth = std::min(pixelW, 4096u);
    packet.pixelHeight = std::min(pixelH, 4096u);
    packet.dpi = static_cast<float>(96.0 * dpr);
    packet.lyricOffsetX = static_cast<float>(std::max<qreal>(0.0, m_lyricOffsetX));
    packet.lyricWidth = static_cast<float>(std::max<qreal>(0.0, m_lyricWidth));
    packet.flags = flags;

    const auto *raw = reinterpret_cast<const uint8_t *>(&packet);
    size_t sentTotal = 0;
    while (sentTotal < sizeof(packet)) {
        const ssize_t n = ::send(m_socketFd, raw + sentTotal, sizeof(packet) - sentTotal, MSG_NOSIGNAL);
        if (n < 0) {
            if (errno == EINTR)
                continue;
            if (errno == EAGAIN || errno == EWOULDBLOCK)
                return;
            disconnectSocket();
            return;
        }
        if (n == 0) {
            disconnectSocket();
            return;
        }
        sentTotal += static_cast<size_t>(n);
    }
}

void HyPlayerCanvasItem::onSocketReadable()
{
    if (m_socketFd < 0)
        return;

    bool gotFrame = false;

    while (m_socketFd >= 0) {
        struct iovec iov {};
        iov.iov_base = m_recvBuffer + m_recvOffset;
        iov.iov_len = sizeof(m_recvBuffer) - m_recvOffset;

        alignas(struct cmsghdr) char controlBuf[CMSG_SPACE(sizeof(int) * 4)] = {};
        struct msghdr msg {};
        msg.msg_iov = &iov;
        msg.msg_iovlen = 1;
        msg.msg_control = controlBuf;
        msg.msg_controllen = sizeof(controlBuf);

        const ssize_t n = ::recvmsg(m_socketFd, &msg, MSG_CMSG_CLOEXEC);
        int receivedFd = -1;
        for (struct cmsghdr *cmsg = CMSG_FIRSTHDR(&msg); cmsg != nullptr; cmsg = CMSG_NXTHDR(&msg, cmsg)) {
            if (cmsg->cmsg_level == SOL_SOCKET && cmsg->cmsg_type == SCM_RIGHTS) {
                const size_t fdCount = (cmsg->cmsg_len - CMSG_LEN(0)) / sizeof(int);
                const auto *fds = reinterpret_cast<const int *>(CMSG_DATA(cmsg));
                for (size_t i = 0; i < fdCount; ++i) {
                    if (receivedFd < 0) {
                        receivedFd = fds[i];
                    } else {
                        ::close(fds[i]);
                    }
                }
            }
        }

        if (n < 0) {
            if (receivedFd >= 0)
                ::close(receivedFd);
            if (errno == EINTR)
                continue;
            if (errno == EAGAIN || errno == EWOULDBLOCK)
                break;
            disconnectSocket();
            return;
        }

        if (n == 0) {
            if (receivedFd >= 0)
                ::close(receivedFd);
            disconnectSocket();
            return;
        }

        m_recvOffset += static_cast<size_t>(n);
        if (m_recvOffset < sizeof(WidgetServerPacket)) {
            if (receivedFd >= 0)
                ::close(receivedFd);
            continue;
        }

        WidgetServerPacket packet {};
        std::memcpy(&packet, m_recvBuffer, sizeof(packet));
        m_recvOffset = 0;

        if (packet.magic != kMagic) {
            if (receivedFd >= 0)
                ::close(receivedFd);
            disconnectSocket();
            return;
        }

        if (packet.type == kMsgBufferAllocated) {
            if (receivedFd >= 0) {
                mapSharedBuffer(receivedFd, packet.field1, packet.field2, packet.field3, packet.field4);
            }
        } else if (packet.type == kMsgFrameReady) {
            if (receivedFd >= 0)
                ::close(receivedFd);

            const bool bright = (packet.field3 & kFrameFlagBrightTheme) != 0;
            bool becameReady = false;
            {
                QMutexLocker locker(&m_frameMutex);
                if (m_mappedPtr && packet.field1 == m_generation && packet.field2 < 2u) {
                    m_currentSlot = packet.field2;
                    m_frameSerial++;
                    gotFrame = true;
                    if (!m_hasFrame) {
                        m_hasFrame = true;
                        becameReady = true;
                    }
                }
            }

            if (becameReady) {
                emit hasFrameChanged();
            }
            if (m_isBrightTheme != bright) {
                m_isBrightTheme = bright;
                emit isBrightThemeChanged();
            }
        } else {
            if (receivedFd >= 0)
                ::close(receivedFd);
        }
    }

    if (gotFrame) {
        update();
    }
}

void HyPlayerCanvasItem::mapSharedBuffer(int fd, uint32_t width, uint32_t height, uint32_t stride, uint32_t generation)
{
    if (width == 0 || height == 0 || stride < width * 4u) {
        ::close(fd);
        return;
    }

    const size_t frameBytes = static_cast<size_t>(stride) * static_cast<size_t>(height);
    const size_t totalBytes = frameBytes * 2u;
    void *ptr = ::mmap(nullptr, totalBytes, PROT_READ, MAP_SHARED, fd, 0);
    ::close(fd);

    if (ptr == MAP_FAILED)
        return;

    QMutexLocker locker(&m_frameMutex);
    unmapSharedBufferLocked();
    m_mappedPtr = static_cast<uint8_t *>(ptr);
    m_mappedBytes = totalBytes;
    m_pixelWidth = width;
    m_pixelHeight = height;
    m_stride = stride;
    m_generation = generation;
    m_currentSlot = 0;
}

void HyPlayerCanvasItem::unmapSharedBufferLocked()
{
    if (m_mappedPtr && m_mappedBytes > 0) {
        ::munmap(m_mappedPtr, m_mappedBytes);
    }
    m_mappedPtr = nullptr;
    m_mappedBytes = 0;
    m_pixelWidth = 0;
    m_pixelHeight = 0;
    m_stride = 0;
    m_generation = 0;
    m_currentSlot = 0;
}

QSGNode *HyPlayerCanvasItem::updatePaintNode(QSGNode *oldNode, UpdatePaintNodeData *)
{
    auto *node = static_cast<QSGSimpleTextureNode *>(oldNode);
    if (!window())
        return node;

    QMutexLocker locker(&m_frameMutex);
    if (!m_mappedPtr || !m_hasFrame || m_pixelWidth == 0 || m_pixelHeight == 0) {
        delete node;
        return nullptr;
    }

    const bool needsUpload = (node == nullptr) ||
                             (m_uploadedSerial != m_frameSerial) ||
                             (m_uploadedWidth != m_pixelWidth) ||
                             (m_uploadedHeight != m_pixelHeight);

    if (!node) {
        node = new QSGSimpleTextureNode();
        node->setOwnsTexture(true);
        node->setFiltering(QSGTexture::Linear);
    }

    if (needsUpload) {
        const uint64_t serial = m_frameSerial;
        const uint32_t w = m_pixelWidth;
        const uint32_t h = m_pixelHeight;
        const size_t frameBytes = static_cast<size_t>(m_stride) * static_cast<size_t>(h);
        const uint8_t *slotPtr = m_mappedPtr + frameBytes * m_currentSlot;

        // Deep-copy into an owning QImage before releasing m_frameMutex: Qt6 RHI defers
        // texture upload until QRhi::endFrame(), by which time a resize could munmap m_mappedPtr.
        QImage ownedImage(static_cast<int>(w),
                          static_cast<int>(h),
                          QImage::Format_ARGB32_Premultiplied);
        if (!ownedImage.isNull()) {
            const size_t copyBytesPerRow = std::min<size_t>(
                static_cast<size_t>(m_stride),
                static_cast<size_t>(ownedImage.bytesPerLine()));
            for (uint32_t y = 0; y < h; ++y) {
                std::memcpy(ownedImage.scanLine(static_cast<int>(y)),
                            slotPtr + static_cast<size_t>(y) * m_stride,
                            copyBytesPerRow);
            }
            locker.unlock();

            QSGTexture *texture = window()->createTextureFromImage(ownedImage, QQuickWindow::TextureHasAlphaChannel);
            if (texture) {
                node->setTexture(texture);
                m_uploadedSerial = serial;
                m_uploadedWidth = w;
                m_uploadedHeight = h;
            }
        }
    }

    node->setRect(boundingRect());
    return node;
}
