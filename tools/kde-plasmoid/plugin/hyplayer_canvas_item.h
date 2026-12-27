#pragma once

#include <QMutex>
#include <QQuickItem>
#include <QSocketNotifier>
#include <QTimer>

#include <cstdint>

class HyPlayerCanvasItem : public QQuickItem
{
    Q_OBJECT

    Q_PROPERTY(bool connected READ connected NOTIFY connectedChanged)
    Q_PROPERTY(bool hasFrame READ hasFrame NOTIFY hasFrameChanged)
    Q_PROPERTY(bool isBrightTheme READ isBrightTheme NOTIFY isBrightThemeChanged)
    Q_PROPERTY(qreal lyricOffsetX READ lyricOffsetX WRITE setLyricOffsetX NOTIFY lyricOffsetXChanged)
    Q_PROPERTY(qreal lyricWidth READ lyricWidth WRITE setLyricWidth NOTIFY lyricWidthChanged)
    Q_PROPERTY(bool boundlessMode READ boundlessMode WRITE setBoundlessMode NOTIFY boundlessModeChanged)
    Q_PROPERTY(bool showLyrics READ showLyrics WRITE setShowLyrics NOTIFY showLyricsChanged)
    Q_PROPERTY(bool active READ active WRITE setActive NOTIFY activeChanged)

public:
    explicit HyPlayerCanvasItem(QQuickItem *parent = nullptr);
    ~HyPlayerCanvasItem() override;

    bool connected() const { return m_connected; }
    bool hasFrame() const { return m_hasFrame; }
    bool isBrightTheme() const { return m_isBrightTheme; }

    qreal lyricOffsetX() const { return m_lyricOffsetX; }
    void setLyricOffsetX(qreal value);

    qreal lyricWidth() const { return m_lyricWidth; }
    void setLyricWidth(qreal value);

    bool boundlessMode() const { return m_boundlessMode; }
    void setBoundlessMode(bool value);

    bool showLyrics() const { return m_showLyrics; }
    void setShowLyrics(bool value);

    bool active() const { return m_active; }
    void setActive(bool value);

signals:
    void connectedChanged();
    void hasFrameChanged();
    void isBrightThemeChanged();
    void lyricOffsetXChanged();
    void lyricWidthChanged();
    void boundlessModeChanged();
    void showLyricsChanged();
    void activeChanged();

protected:
    QSGNode *updatePaintNode(QSGNode *oldNode, UpdatePaintNodeData *data) override;
    void geometryChange(const QRectF &newGeometry, const QRectF &oldGeometry) override;
    void itemChange(ItemChange change, const ItemChangeData &value) override;

private slots:
    void tryConnect();
    void onSocketReadable();
    void sendConfigNow();

private:
    void scheduleConfigSend();
    void disconnectSocket();
    void mapSharedBuffer(int fd, uint32_t width, uint32_t height, uint32_t stride, uint32_t generation);
    void unmapSharedBufferLocked();
    QString resolveSocketPath() const;

    int m_socketFd = -1;
    QSocketNotifier *m_readNotifier = nullptr;
    QTimer m_reconnectTimer;
    QTimer m_configDebounceTimer;

    bool m_connected = false;
    bool m_hasFrame = false;
    bool m_isBrightTheme = false;
    qreal m_lyricOffsetX = 0.0;
    qreal m_lyricWidth = 0.0;
    bool m_boundlessMode = true;
    bool m_showLyrics = true;
    bool m_active = true;

    uint8_t m_recvBuffer[24] = {};
    size_t m_recvOffset = 0;

    mutable QMutex m_frameMutex;
    uint8_t *m_mappedPtr = nullptr;
    size_t m_mappedBytes = 0;
    uint32_t m_pixelWidth = 0;
    uint32_t m_pixelHeight = 0;
    uint32_t m_stride = 0;
    uint32_t m_generation = 0;
    uint32_t m_currentSlot = 0;
    uint64_t m_frameSerial = 0;
    uint64_t m_uploadedSerial = 0;
    uint32_t m_uploadedWidth = 0;
    uint32_t m_uploadedHeight = 0;
};
