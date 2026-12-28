#include "hyplayer_canvas_item.h"

#include <QImage>
#include <QMetaObject>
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
constexpr uint32_t kVersion = 3u;

constexpr uint32_t kMsgBufferAllocated = 1u;
constexpr uint32_t kMsgFrameReady = 2u;
constexpr uint32_t kMsgInvalidate = 3u;

constexpr uint32_t kRequestFlagBoundless = 1u << 0;
constexpr uint32_t kRequestFlagShowLyrics = 1u << 1;
constexpr uint32_t kRequestFlagShowTranslation = 1u << 2;
constexpr uint32_t kRequestFlagShowTransliteration = 1u << 3;

constexpr uint32_t kFrameFlagBrightTheme = 1u << 0;
constexpr uint32_t kFrameFlagNeedsMoreFrames = 1u << 2;

constexpr qint64 kMinContinuousFrameIntervalMs = 15; // ~60fps cap on high-refresh displays

#pragma pack(push, 1)
struct WidgetFrameRequestPacket {
    uint32_t magic;
    uint32_t version;
    uint32_t pixelWidth;
    uint32_t pixelHeight;
    float dpi;
    float lyricOffsetX;
    float lyricWidth;
    uint32_t flags;
    float lyricFontSize;
    float translationFontSize;
    float transliterationFontSize;
    float lyricFontScale;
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

static_assert(sizeof(WidgetFrameRequestPacket) == 48);
static_assert(sizeof(WidgetServerPacket) == 24);

} // namespace

HyPlayerCanvasItem::HyPlayerCanvasItem(QQuickItem *parent)
    : QQuickItem(parent)
{
    setFlag(ItemHasContents, true);

    m_reconnectTimer.setInterval(1500);
    m_reconnectTimer.setSingleShot(false);
    connect(&m_reconnectTimer, &QTimer::timeout, this, &HyPlayerCanvasItem::tryConnect);

    m_resizeDebounceTimer.setInterval(50);
    m_resizeDebounceTimer.setSingleShot(true);
    connect(&m_resizeDebounceTimer, &QTimer::timeout, this, [this]() {
        {
            QMutexLocker locker(&m_frameMutex);
            m_dirty = true;
        }
        update();
    });

    // Only nudges update() so frame requests remain strictly gated by updatePaintNode() / compositor VSync.
    m_frameThrottleTimer.setSingleShot(true);
    connect(&m_frameThrottleTimer, &QTimer::timeout, this, &QQuickItem::update);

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
    markDirtyAndUpdate();
}

void HyPlayerCanvasItem::setLyricWidth(qreal value)
{
    if (qFuzzyCompare(m_lyricWidth, value))
        return;
    m_lyricWidth = value;
    emit lyricWidthChanged();
    markDirtyAndUpdate();
}

void HyPlayerCanvasItem::setLyricFontSize(qreal value)
{
    if (qFuzzyCompare(m_lyricFontSize, value))
        return;
    m_lyricFontSize = value;
    emit lyricFontSizeChanged();
    markDirtyAndUpdate();
}

void HyPlayerCanvasItem::setTranslationFontSize(qreal value)
{
    if (qFuzzyCompare(m_translationFontSize, value))
        return;
    m_translationFontSize = value;
    emit translationFontSizeChanged();
    markDirtyAndUpdate();
}

void HyPlayerCanvasItem::setTransliterationFontSize(qreal value)
{
    if (qFuzzyCompare(m_transliterationFontSize, value))
        return;
    m_transliterationFontSize = value;
    emit transliterationFontSizeChanged();
    markDirtyAndUpdate();
}

void HyPlayerCanvasItem::setLyricFontScale(qreal value)
{
    if (qFuzzyCompare(m_lyricFontScale, value))
        return;
    m_lyricFontScale = value;
    emit lyricFontScaleChanged();
    markDirtyAndUpdate();
}

void HyPlayerCanvasItem::setBoundlessMode(bool value)
{
    if (m_boundlessMode == value)
        return;
    m_boundlessMode = value;
    emit boundlessModeChanged();
    markDirtyAndUpdate();
}

void HyPlayerCanvasItem::setShowLyrics(bool value)
{
    if (m_showLyrics == value)
        return;
    m_showLyrics = value;
    emit showLyricsChanged();
    markDirtyAndUpdate();
}

void HyPlayerCanvasItem::setShowTranslation(bool value)
{
    if (m_showTranslation == value)
        return;
    m_showTranslation = value;
    emit showTranslationChanged();
    markDirtyAndUpdate();
}

void HyPlayerCanvasItem::setShowTransliteration(bool value)
{
    if (m_showTransliteration == value)
        return;
    m_showTransliteration = value;
    emit showTransliterationChanged();
    markDirtyAndUpdate();
}

void HyPlayerCanvasItem::setActive(bool value)
{
    if (m_active == value)
        return;
    m_active = value;
    emit activeChanged();
    markDirtyAndUpdate();
}

void HyPlayerCanvasItem::geometryChange(const QRectF &newGeometry, const QRectF &oldGeometry)
{
    QQuickItem::geometryChange(newGeometry, oldGeometry);
    if (newGeometry.size() != oldGeometry.size()) {
        markDirtyAndUpdate(/*debounceResize=*/m_hasFrame);
    }
}

void HyPlayerCanvasItem::itemChange(ItemChange change, const ItemChangeData &value)
{
    QQuickItem::itemChange(change, value);
    if (change == ItemSceneChange) {
        if (value.window) {
            connect(value.window, &QQuickWindow::visibleChanged,
                    this, &HyPlayerCanvasItem::onWindowStateChanged, Qt::UniqueConnection);
            connect(value.window, &QQuickWindow::screenChanged,
                    this, &HyPlayerCanvasItem::onWindowStateChanged, Qt::UniqueConnection);
        }
        markDirtyAndUpdate();
    } else if (change == ItemVisibleHasChanged) {
        markDirtyAndUpdate();
    }
}

void HyPlayerCanvasItem::onWindowStateChanged()
{
    markDirtyAndUpdate();
}

bool HyPlayerCanvasItem::isEffectivelyVisible() const
{
    return m_active && isVisible() && window() && window()->isVisible();
}

void HyPlayerCanvasItem::markDirtyAndUpdate(bool debounceResize)
{
    if (debounceResize) {
        m_resizeDebounceTimer.start();
        update();
        return;
    }

    m_resizeDebounceTimer.stop();
    {
        QMutexLocker locker(&m_frameMutex);
        m_dirty = true;
    }
    update();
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
    {
        QMutexLocker locker(&m_frameMutex);
        m_requestInFlight = false;
        m_nextRequestQueued = false;
        m_needsMoreFrames = false;
        m_dirty = true;
    }

    if (!m_connected) {
        m_connected = true;
        emit connectedChanged();
    }

    update();
}

void HyPlayerCanvasItem::disconnectSocket()
{
    m_resizeDebounceTimer.stop();
    m_frameThrottleTimer.stop();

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
        m_requestInFlight = false;
        m_nextRequestQueued = false;
        m_needsMoreFrames = false;
        m_dirty = true;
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

void HyPlayerCanvasItem::triggerQueuedFrameRequest()
{
    bool dirty = false;
    bool needsMore = false;
    {
        QMutexLocker locker(&m_frameMutex);
        m_nextRequestQueued = false;
        if (m_requestInFlight)
            return;
        dirty = m_dirty;
        needsMore = m_needsMoreFrames;
    }

    if (m_socketFd < 0 || !isEffectivelyVisible() || m_resizeDebounceTimer.isActive())
        return;

    if (!dirty && !needsMore)
        return;

    if (!dirty && m_lastRequestClock.isValid()) {
        const qint64 elapsed = m_lastRequestClock.elapsed();
        if (elapsed < kMinContinuousFrameIntervalMs) {
            m_frameThrottleTimer.start(static_cast<int>(kMinContinuousFrameIntervalMs - elapsed));
            return;
        }
    }

    sendFrameRequestNow();
}

void HyPlayerCanvasItem::sendFrameRequestNow()
{
    m_frameThrottleTimer.stop();
    if (m_socketFd < 0 || !isEffectivelyVisible())
        return;

    const qreal dpr = window() ? std::max<qreal>(0.5, window()->effectiveDevicePixelRatio()) : 1.0;
    const uint32_t pixelW = width() > 0 ? static_cast<uint32_t>(std::lround(width() * dpr)) : 0u;
    const uint32_t pixelH = height() > 0 ? static_cast<uint32_t>(std::lround(height() * dpr)) : 0u;
    if (pixelW == 0 || pixelH == 0)
        return;

    uint32_t flags = 0;
    if (m_boundlessMode) flags |= kRequestFlagBoundless;
    if (m_showLyrics) flags |= kRequestFlagShowLyrics;
    if (m_showTranslation) flags |= kRequestFlagShowTranslation;
    if (m_showTransliteration) flags |= kRequestFlagShowTransliteration;

    WidgetFrameRequestPacket packet {};
    packet.magic = kMagic;
    packet.version = kVersion;
    packet.pixelWidth = std::min(pixelW, 4096u);
    packet.pixelHeight = std::min(pixelH, 4096u);
    packet.dpi = static_cast<float>(96.0 * dpr);
    packet.lyricOffsetX = static_cast<float>(std::max<qreal>(0.0, m_lyricOffsetX));
    packet.lyricWidth = static_cast<float>(std::max<qreal>(0.0, m_lyricWidth));
    packet.flags = flags;
    packet.lyricFontSize = static_cast<float>(std::max<qreal>(0.0, m_lyricFontSize));
    packet.translationFontSize = static_cast<float>(std::max<qreal>(0.0, m_translationFontSize));
    packet.transliterationFontSize = static_cast<float>(std::max<qreal>(0.0, m_transliterationFontSize));
    packet.lyricFontScale = static_cast<float>(std::max<qreal>(0.0, m_lyricFontScale));

    {
        QMutexLocker locker(&m_frameMutex);
        m_dirty = false;
        m_requestInFlight = true;
    }

    const auto *raw = reinterpret_cast<const uint8_t *>(&packet);
    size_t sentTotal = 0;
    while (sentTotal < sizeof(packet)) {
        const ssize_t n = ::send(m_socketFd, raw + sentTotal, sizeof(packet) - sentTotal, MSG_NOSIGNAL);
        if (n < 0) {
            if (errno == EINTR)
                continue;
            if ((errno == EAGAIN || errno == EWOULDBLOCK) && sentTotal == 0) {
                {
                    QMutexLocker locker(&m_frameMutex);
                    m_requestInFlight = false;
                    m_dirty = true;
                }
                m_frameThrottleTimer.start(30);
                return;
            }
            disconnectSocket();
            return;
        }
        if (n == 0) {
            disconnectSocket();
            return;
        }
        sentTotal += static_cast<size_t>(n);
    }

    m_lastRequestClock.restart();
}

void HyPlayerCanvasItem::onSocketReadable()
{
    if (m_socketFd < 0)
        return;

    bool shouldUpdate = false;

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

            const bool bright = (packet.field2 & kFrameFlagBrightTheme) != 0;
            const bool needsMore = (packet.field2 & kFrameFlagNeedsMoreFrames) != 0;
            bool becameReady = false;
            {
                QMutexLocker locker(&m_frameMutex);
                m_requestInFlight = false;
                m_needsMoreFrames = needsMore;
                if (m_mappedPtr && packet.field1 == m_generation) {
                    m_frameSerial++;
                    shouldUpdate = true;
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
        } else if (packet.type == kMsgInvalidate) {
            if (receivedFd >= 0)
                ::close(receivedFd);
            {
                QMutexLocker locker(&m_frameMutex);
                m_dirty = true;
            }
            shouldUpdate = true;
        } else {
            if (receivedFd >= 0)
                ::close(receivedFd);
        }
    }

    if (shouldUpdate) {
        update();
    }
}

void HyPlayerCanvasItem::mapSharedBuffer(int fd, uint32_t width, uint32_t height, uint32_t stride, uint32_t generation)
{
    if (width == 0 || height == 0 || stride < width * 4u) {
        ::close(fd);
        return;
    }

    const size_t totalBytes = static_cast<size_t>(stride) * static_cast<size_t>(height);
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
}

QSGNode *HyPlayerCanvasItem::updatePaintNode(QSGNode *oldNode, UpdatePaintNodeData *)
{
    auto *node = static_cast<QSGSimpleTextureNode *>(oldNode);
    if (!window())
        return node;

    bool shouldQueueNextRequest = false;

    QMutexLocker locker(&m_frameMutex);
    if (!m_mappedPtr || !m_hasFrame || m_pixelWidth == 0 || m_pixelHeight == 0) {
        if (m_connected && isEffectivelyVisible() && width() > 0 && height() > 0 &&
            !m_requestInFlight && !m_nextRequestQueued && (m_dirty || m_needsMoreFrames)) {
            m_nextRequestQueued = true;
            shouldQueueNextRequest = true;
        }
        locker.unlock();

        if (shouldQueueNextRequest) {
            QMetaObject::invokeMethod(this, &HyPlayerCanvasItem::triggerQueuedFrameRequest, Qt::QueuedConnection);
        }

        delete node;
        return nullptr;
    }

    // Single-buffered memfd is owned exclusively by the server while m_requestInFlight is true.
    const bool canReadBuffer = !m_requestInFlight;
    const bool needsUpload = canReadBuffer &&
                             ((node == nullptr) ||
                              (m_uploadedSerial != m_frameSerial) ||
                              (m_uploadedWidth != m_pixelWidth) ||
                              (m_uploadedHeight != m_pixelHeight));

    if (!node && !canReadBuffer) {
        return nullptr;
    }

    if (!node) {
        node = new QSGSimpleTextureNode();
        node->setOwnsTexture(true);
        node->setFiltering(QSGTexture::Linear);
    }

    QImage ownedImage;
    uint64_t uploadSerial = 0;
    uint32_t uploadW = 0;
    uint32_t uploadH = 0;

    if (needsUpload) {
        uploadSerial = m_frameSerial;
        uploadW = m_pixelWidth;
        uploadH = m_pixelHeight;

        // Deep-copy into an owning QImage before unlocking m_frameMutex and before requesting
        // the next frame so the server can safely overwrite the single-buffered memfd.
        ownedImage = QImage(static_cast<int>(uploadW),
                            static_cast<int>(uploadH),
                            QImage::Format_ARGB32_Premultiplied);
        if (!ownedImage.isNull()) {
            const size_t copyBytesPerRow = std::min<size_t>(
                static_cast<size_t>(m_stride),
                static_cast<size_t>(ownedImage.bytesPerLine()));
            for (uint32_t y = 0; y < uploadH; ++y) {
                std::memcpy(ownedImage.scanLine(static_cast<int>(y)),
                            m_mappedPtr + static_cast<size_t>(y) * m_stride,
                            copyBytesPerRow);
            }
        }
    }

    if (m_connected && isEffectivelyVisible() && width() > 0 && height() > 0 &&
        !m_requestInFlight && !m_nextRequestQueued && (m_dirty || m_needsMoreFrames)) {
        m_nextRequestQueued = true;
        shouldQueueNextRequest = true;
    }

    locker.unlock();

    if (!ownedImage.isNull()) {
        QSGTexture *texture = window()->createTextureFromImage(ownedImage, QQuickWindow::TextureHasAlphaChannel);
        if (texture) {
            node->setTexture(texture);
            m_uploadedSerial = uploadSerial;
            m_uploadedWidth = uploadW;
            m_uploadedHeight = uploadH;
        }
    }

    if (shouldQueueNextRequest) {
        QMetaObject::invokeMethod(this, &HyPlayerCanvasItem::triggerQueuedFrameRequest, Qt::QueuedConnection);
    }

    node->setRect(boundingRect());
    return node;
}
