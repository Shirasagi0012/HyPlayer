import QtQuick
import QtQuick.Layouts
import QtQuick.Controls as QQC2
import QtQuick.Effects
import org.kde.plasma.plasmoid
import org.kde.plasma.core as PlasmaCore
import org.kde.plasma.private.mpris as Mpris
import org.kde.kirigami as Kirigami
import "HyPlayerWidget" 1.0

PlasmoidItem {
    id: root

    Plasmoid.backgroundHints: PlasmaCore.Types.NoBackground
    preferredRepresentation: fullRepresentation
    switchWidth: 160
    switchHeight: 160

    property var hyPlayer: null
    property bool isPlaying: hyPlayer !== null && hyPlayer.playbackStatus === Mpris.PlaybackStatus.Playing
    property real displayPositionUs: 0
    property bool seeking: false
    property real seekFraction: 0

    function formatTimeUs(us) {
        if (!us || us <= 0) return "0:00";
        const totalSec = Math.floor(us / 1000000);
        const mins = Math.floor(totalSec / 60);
        const secs = totalSec % 60;
        return mins + ":" + (secs < 10 ? "0" + secs : secs);
    }

    function updatePositionFromPlayer() {
        if (!hyPlayer || seeking) return;
        displayPositionUs = hyPlayer.position;
    }

    Mpris.Mpris2Model {
        id: mprisModel
    }

    Instantiator {
        id: playerTracker
        model: mprisModel
        delegate: QtObject {
            required property string identity
            required property string desktopEntry
            required property var container
            readonly property bool isHyPlayer:
                identity === "HyPlayer" ||
                (desktopEntry && desktopEntry.toLowerCase().indexOf("hyplayer") !== -1)

            onIsHyPlayerChanged: root.refreshHyPlayer()
            Component.onCompleted: root.refreshHyPlayer()
            Component.onDestruction: Qt.callLater(root.refreshHyPlayer)
        }
    }

    function refreshHyPlayer() {
        let found = null;
        for (let i = 0; i < playerTracker.count; ++i) {
            const item = playerTracker.objectAt(i);
            if (item && item.isHyPlayer && item.container) {
                found = item.container;
                break;
            }
        }
        if (!found && mprisModel.currentPlayer && mprisModel.currentPlayer.identity === "HyPlayer") {
            found = mprisModel.currentPlayer;
        }
        if (hyPlayer !== found) {
            hyPlayer = found;
            if (hyPlayer) {
                hyPlayer.updatePosition();
                displayPositionUs = hyPlayer.position;
            } else {
                displayPositionUs = 0;
            }
        }
    }

    Connections {
        target: root.hyPlayer
        ignoreUnknownSignals: true
        function onPositionChanged() { root.updatePositionFromPlayer(); }
        function onTrackChanged() {
            if (root.hyPlayer) {
                root.hyPlayer.updatePosition();
                root.displayPositionUs = root.hyPlayer.position;
            }
        }
        function onPlaybackStatusChanged() {
            if (root.hyPlayer) {
                root.hyPlayer.updatePosition();
                root.displayPositionUs = root.hyPlayer.position;
            }
        }
    }

    Timer {
        interval: 500
        repeat: true
        running: root.isPlaying && !root.seeking && root.hyPlayer !== null
        onTriggered: {
            if (!root.hyPlayer) return;
            const rate = root.hyPlayer.rate > 0 ? root.hyPlayer.rate : 1.0;
            const nextPos = root.displayPositionUs + 500000 * rate;
            root.displayPositionUs = root.hyPlayer.length > 0
                ? Math.min(nextPos, root.hyPlayer.length)
                : nextPos;
        }
    }

    compactRepresentation: Item {
        Layout.minimumWidth: Kirigami.Units.iconSizes.medium
        Layout.minimumHeight: Kirigami.Units.iconSizes.medium

        Kirigami.Icon {
            anchors.fill: parent
            source: root.isPlaying ? "media-playback-start" : "media-playback-pause"
        }

        MouseArea {
            anchors.fill: parent
            onClicked: root.expanded = !root.expanded
        }
    }

    fullRepresentation: Item {
        id: cardRoot
        Layout.preferredWidth: 640
        Layout.preferredHeight: 300
        Layout.minimumWidth: 260
        Layout.minimumHeight: 160

        property bool hovered: hoverHandler.hovered || progressArea.containsMouse || progressArea.pressed
        readonly property bool inEditMode: Plasmoid.containment?.corona?.editMode ?? false
        readonly property bool isActiveSession: canvas.connected || root.hyPlayer !== null
        readonly property bool showCard: isActiveSession || inEditMode
        readonly property bool wideBoundless: width >= 420 && width > height * 1.1
        readonly property real coverColumnWidth: wideBoundless ? Math.min(height, width * 0.45) : 0
        readonly property real lyricAreaOffsetX: wideBoundless ? coverColumnWidth + 6 : 20
        readonly property real lyricAreaWidth: Math.max(80, width - lyricAreaOffsetX - 20)
        readonly property color fgPrimary: canvas.isBrightTheme ? "#EB000000" : "#F5FFFFFF"
        readonly property color fgSecondary: canvas.isBrightTheme ? "#B0000000" : "#B8FFFFFF"
        readonly property color fgMuted: canvas.isBrightTheme ? "#70000000" : "#78FFFFFF"

        HoverHandler {
            id: hoverHandler
        }

        // Rounded card mask for clipping Skia canvas + boundless cover + edge progress.
        Item {
            id: cardMask
            anchors.fill: parent
            visible: false
            layer.enabled: cardContent.visible && width >= 2 && height >= 2
            Rectangle {
                anchors.fill: parent
                radius: 20
                color: "#FFFFFFFF"
            }
        }

        Item {
            id: cardContent
            anchors.fill: parent
            opacity: cardRoot.showCard ? 1.0 : 0.0
            visible: opacity > 0.001
            layer.enabled: visible && width >= 2 && height >= 2
            layer.effect: MultiEffect {
                maskEnabled: true
                maskSource: cardMask
                maskThresholdMin: 0.5
                maskSpreadAtMin: 1.0
            }

            Behavior on opacity {
                NumberAnimation { duration: 220; easing.type: Easing.OutCubic }
            }

            // Fallback dark backdrop before first Skia frame arrives.
            Rectangle {
                anchors.fill: parent
                gradient: Gradient {
                    orientation: Gradient.Horizontal
                    GradientStop { position: 0.0; color: "#E6161B2A" }
                    GradientStop { position: 1.0; color: "#E6101522" }
                }
            }

            // Layer 0: Live HyPlayer Skia canvas (Isolation/LikeApple + Spectrum + Lyrics).
            HyPlayerCanvas {
                id: canvas
                anchors.fill: parent
                active: root.visible
                boundlessMode: cardRoot.wideBoundless
                showLyrics: true
                showTranslation: Plasmoid.configuration.showTranslation
                showTransliteration: Plasmoid.configuration.showTransliteration
                lyricOffsetX: cardRoot.lyricAreaOffsetX
                lyricWidth: cardRoot.lyricAreaWidth
                lyricFontSize: Plasmoid.configuration.lyricFontSize
                translationFontSize: Plasmoid.configuration.translationFontSize
                transliterationFontSize: Plasmoid.configuration.transliterationFontSize
                lyricFontScale: Plasmoid.configuration.lyricFontScale / 100.0
            }

            // Layer 1 (left): Boundless cover with exact sine right-edge fade shader + bottom shade.
            Item {
                id: boundlessCoverHost
                anchors.left: parent.left
                anchors.top: parent.top
                anchors.bottom: parent.bottom
                width: cardRoot.coverColumnWidth
                visible: cardRoot.wideBoundless && width >= 2 && height >= 2 && root.hyPlayer !== null && root.hyPlayer.artUrl !== ""
                layer.enabled: visible
                layer.effect: ShaderEffect {
                    property var source
                    fragmentShader: Qt.resolvedUrl("boundless_fade.frag.qsb")
                }

                Image {
                    id: coverImage
                    anchors.fill: parent
                    source: root.hyPlayer ? root.hyPlayer.artUrl : ""
                    fillMode: Image.PreserveAspectCrop
                    asynchronous: true
                    smooth: true
                    mipmap: true
                }

                // Bottom shade matching ExpandedPlayer CoverShadeBorder for legible controls.
                Rectangle {
                    anchors.fill: parent
                    gradient: Gradient {
                        GradientStop { position: 0.25; color: "#00000000" }
                        GradientStop {
                            position: 0.70
                            color: canvas.isBrightTheme ? "#8CFFFFFF" : "#99000000"
                        }
                        GradientStop {
                            position: 1.00
                            color: canvas.isBrightTheme ? "#CCFFFFFF" : "#D9000000"
                        }
                    }
                }
            }

            // Layer 2: Song metadata & hover-expanded MPRIS controls.
            Item {
                id: controlsRegion
                anchors.left: parent.left
                anchors.bottom: parent.bottom
                anchors.bottomMargin: 12
                anchors.leftMargin: 16
                width: cardRoot.wideBoundless
                    ? Math.max(160, cardRoot.coverColumnWidth - 28)
                    : Math.max(160, parent.width - 32)
                height: controlsColumn.implicitHeight
                visible: root.hyPlayer !== null

                ColumnLayout {
                    id: controlsColumn
                    anchors.left: parent.left
                    anchors.right: parent.right
                    anchors.bottom: parent.bottom
                    spacing: 4

                    QQC2.Label {
                        Layout.fillWidth: true
                        text: root.hyPlayer && root.hyPlayer.track ? root.hyPlayer.track : "HyPlayer"
                        color: cardRoot.fgPrimary
                        font.pixelSize: 20
                        font.weight: Font.DemiBold
                        elide: Text.ElideRight
                    }

                    QQC2.Label {
                        Layout.fillWidth: true
                        text: {
                            if (!root.hyPlayer) return "";
                            const parts = [];
                            if (root.hyPlayer.artist) parts.push(root.hyPlayer.artist);
                            if (root.hyPlayer.album) parts.push(root.hyPlayer.album);
                            return parts.join(" · ");
                        }
                        color: cardRoot.fgSecondary
                        font.pixelSize: 12
                        elide: Text.ElideRight
                        visible: text.length > 0
                    }

                    // Hover-expanded inline playback transport bar.
                    RowLayout {
                        id: transportRow
                        Layout.fillWidth: true
                        Layout.topMargin: cardRoot.hovered ? 6 : 0
                        Layout.preferredHeight: cardRoot.hovered ? 34 : 0
                        opacity: cardRoot.hovered ? 1.0 : 0.0
                        clip: true
                        spacing: 6

                        Behavior on Layout.preferredHeight {
                            NumberAnimation { duration: 180; easing.type: Easing.OutCubic }
                        }
                        Behavior on opacity {
                            NumberAnimation { duration: 150 }
                        }

                        QQC2.ToolButton {
                            implicitWidth: 32
                            implicitHeight: 32
                            icon.name: "media-skip-backward"
                            icon.color: cardRoot.fgPrimary
                            enabled: root.hyPlayer !== null && root.hyPlayer.canGoPrevious
                            onClicked: if (root.hyPlayer) root.hyPlayer.Previous()
                        }

                        QQC2.ToolButton {
                            implicitWidth: 34
                            implicitHeight: 34
                            icon.name: root.isPlaying ? "media-playback-pause" : "media-playback-start"
                            icon.color: cardRoot.fgPrimary
                            enabled: root.hyPlayer !== null && (root.hyPlayer.canPlay || root.hyPlayer.canPause)
                            onClicked: if (root.hyPlayer) root.hyPlayer.PlayPause()
                        }

                        QQC2.ToolButton {
                            implicitWidth: 32
                            implicitHeight: 32
                            icon.name: "media-skip-forward"
                            icon.color: cardRoot.fgPrimary
                            enabled: root.hyPlayer !== null && root.hyPlayer.canGoNext
                            onClicked: if (root.hyPlayer) root.hyPlayer.Next()
                        }

                        Item { Layout.fillWidth: true }

                        QQC2.Label {
                            text: {
                                if (!root.hyPlayer || root.hyPlayer.length <= 0) return "";
                                const cur = root.seeking
                                    ? root.seekFraction * root.hyPlayer.length
                                    : root.displayPositionUs;
                                return root.formatTimeUs(cur) + " / " + root.formatTimeUs(root.hyPlayer.length);
                            }
                            color: cardRoot.fgSecondary
                            font.pixelSize: 11
                            font.family: "monospace"
                        }
                    }
                }
            }

            // Edit-mode-only placeholder when HyPlayer is not running.
            ColumnLayout {
                anchors.centerIn: parent
                spacing: 6
                visible: cardRoot.inEditMode && !cardRoot.isActiveSession

                Kirigami.Icon {
                    Layout.alignment: Qt.AlignHCenter
                    implicitWidth: 36
                    implicitHeight: 36
                    source: "audio-x-generic"
                    color: "#B8FFFFFF"
                }
                QQC2.Label {
                    Layout.alignment: Qt.AlignHCenter
                    text: "HyPlayer 无界小组件"
                    color: "#F0FFFFFF"
                    font.pixelSize: 16
                    font.weight: Font.DemiBold
                }
                QQC2.Label {
                    Layout.alignment: Qt.AlignHCenter
                    text: "编辑模式占位（HyPlayer 启动后自动显示）"
                    color: "#98FFFFFF"
                    font.pixelSize: 12
                }
            }

            // Bottom edge boundless progress bar (draggable/clickable Seek via MPRIS).
            Item {
                id: edgeProgress
                anchors.left: parent.left
                anchors.right: parent.right
                anchors.bottom: parent.bottom
                height: progressArea.containsMouse || progressArea.pressed ? 8 : 4
                visible: root.hyPlayer !== null && root.hyPlayer.length > 0

                Behavior on height { NumberAnimation { duration: 120 } }

                readonly property real fraction: {
                    if (!root.hyPlayer || root.hyPlayer.length <= 0) return 0;
                    if (root.seeking) return root.seekFraction;
                    return Math.max(0, Math.min(1, root.displayPositionUs / root.hyPlayer.length));
                }

                Rectangle {
                    anchors.fill: parent
                    color: canvas.isBrightTheme ? "#26000000" : "#2EFFFFFF"
                }

                Rectangle {
                    anchors.left: parent.left
                    anchors.top: parent.top
                    anchors.bottom: parent.bottom
                    width: parent.width * edgeProgress.fraction
                    color: cardRoot.fgPrimary
                }

                MouseArea {
                    id: progressArea
                    anchors.left: parent.left
                    anchors.right: parent.right
                    anchors.bottom: parent.bottom
                    height: 16
                    hoverEnabled: true
                    enabled: root.hyPlayer !== null && root.hyPlayer.canSeek && root.hyPlayer.length > 0
                    cursorShape: Qt.PointingHandCursor

                    function updateSeek(mouseX) {
                        root.seekFraction = Math.max(0, Math.min(1, mouseX / width));
                    }

                    onPressed: (mouse) => {
                        root.seeking = true;
                        updateSeek(mouse.x);
                    }
                    onPositionChanged: (mouse) => {
                        if (pressed) updateSeek(mouse.x);
                    }
                    onReleased: (mouse) => {
                        updateSeek(mouse.x);
                        if (root.hyPlayer && root.hyPlayer.length > 0) {
                            const targetUs = Math.round(root.seekFraction * root.hyPlayer.length);
                            root.displayPositionUs = targetUs;
                            root.hyPlayer.position = targetUs;
                        }
                        root.seeking = false;
                    }
                    onCanceled: {
                        root.seeking = false;
                    }
                }
            }
        }

        // Subtle glass border around rounded card.
        Rectangle {
            anchors.fill: parent
            radius: 20
            color: "transparent"
            border.width: 1
            border.color: canvas.isBrightTheme ? "#22000000" : "#26FFFFFF"
            opacity: cardContent.opacity
            visible: cardContent.visible
        }
    }
}
