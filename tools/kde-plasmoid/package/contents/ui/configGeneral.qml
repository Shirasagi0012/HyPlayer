import QtQuick
import QtQuick.Controls as QQC2
import QtQuick.Layouts
import org.kde.kcmutils as KCM
import org.kde.kirigami as Kirigami

KCM.SimpleKCM {
    id: root

    property int cfg_lyricFontSize: 0
    property int cfg_translationFontSize: 0
    property int cfg_transliterationFontSize: 0
    property int cfg_lyricFontScale: 100
    property alias cfg_showTranslation: showTranslationCheck.checked
    property alias cfg_showTransliteration: showTransliterationCheck.checked

    Kirigami.FormLayout {
        Kirigami.Separator {
            Kirigami.FormData.isSection: true
            Kirigami.FormData.label: "歌词字号"
        }

        RowLayout {
            Kirigami.FormData.label: "主歌词字号："
            spacing: Kirigami.Units.smallSpacing

            QQC2.CheckBox {
                id: lyricAutoCheck
                text: "自动"
                onToggled: root.cfg_lyricFontSize = checked ? 0 : lyricSizeSpin.value
                Binding on checked {
                    value: root.cfg_lyricFontSize <= 0
                }
            }

            QQC2.SpinBox {
                id: lyricSizeSpin
                from: 10
                to: 48
                editable: true
                enabled: root.cfg_lyricFontSize > 0
                value: 18
                onValueModified: {
                    if (root.cfg_lyricFontSize > 0) {
                        root.cfg_lyricFontSize = value;
                    }
                }
                Binding on value {
                    when: root.cfg_lyricFontSize > 0
                    value: root.cfg_lyricFontSize
                }
            }

            QQC2.Label {
                text: "px"
                opacity: lyricSizeSpin.enabled ? 0.85 : 0.45
            }
        }

        RowLayout {
            Kirigami.FormData.label: "自动字号缩放："
            enabled: root.cfg_lyricFontSize <= 0
            spacing: Kirigami.Units.smallSpacing

            QQC2.Slider {
                id: fontScaleSlider
                Layout.preferredWidth: 180
                from: 50
                to: 200
                stepSize: 5
                snapMode: QQC2.Slider.SnapAlways
                onMoved: root.cfg_lyricFontScale = Math.round(value)
                Binding on value {
                    value: root.cfg_lyricFontScale
                }
            }

            QQC2.Label {
                Layout.minimumWidth: 44
                horizontalAlignment: Text.AlignRight
                text: root.cfg_lyricFontScale + "%"
            }

            QQC2.ToolButton {
                icon.name: "edit-undo"
                enabled: root.cfg_lyricFontScale !== 100
                QQC2.ToolTip.visible: hovered
                QQC2.ToolTip.text: "恢复 100%"
                onClicked: root.cfg_lyricFontScale = 100
            }
        }

        RowLayout {
            Kirigami.FormData.label: "翻译字号："
            enabled: showTranslationCheck.checked
            spacing: Kirigami.Units.smallSpacing

            QQC2.CheckBox {
                id: translationAutoCheck
                text: "自动"
                onToggled: root.cfg_translationFontSize = checked ? 0 : translationSizeSpin.value
                Binding on checked {
                    value: root.cfg_translationFontSize <= 0
                }
            }

            QQC2.SpinBox {
                id: translationSizeSpin
                from: 8
                to: 36
                editable: true
                enabled: showTranslationCheck.checked && root.cfg_translationFontSize > 0
                value: 12
                onValueModified: {
                    if (root.cfg_translationFontSize > 0) {
                        root.cfg_translationFontSize = value;
                    }
                }
                Binding on value {
                    when: root.cfg_translationFontSize > 0
                    value: root.cfg_translationFontSize
                }
            }

            QQC2.Label {
                text: "px"
                opacity: translationSizeSpin.enabled ? 0.85 : 0.45
            }
        }

        RowLayout {
            Kirigami.FormData.label: "音译 / 罗马音字号："
            enabled: showTransliterationCheck.checked
            spacing: Kirigami.Units.smallSpacing

            QQC2.CheckBox {
                id: transliterationAutoCheck
                text: "自动"
                onToggled: root.cfg_transliterationFontSize = checked ? 0 : transliterationSizeSpin.value
                Binding on checked {
                    value: root.cfg_transliterationFontSize <= 0
                }
            }

            QQC2.SpinBox {
                id: transliterationSizeSpin
                from: 8
                to: 36
                editable: true
                enabled: showTransliterationCheck.checked && root.cfg_transliterationFontSize > 0
                value: 12
                onValueModified: {
                    if (root.cfg_transliterationFontSize > 0) {
                        root.cfg_transliterationFontSize = value;
                    }
                }
                Binding on value {
                    when: root.cfg_transliterationFontSize > 0
                    value: root.cfg_transliterationFontSize
                }
            }

            QQC2.Label {
                text: "px"
                opacity: transliterationSizeSpin.enabled ? 0.85 : 0.45
            }
        }

        Kirigami.Separator {
            Kirigami.FormData.isSection: true
            Kirigami.FormData.label: "歌词内容"
        }

        QQC2.CheckBox {
            id: showTranslationCheck
            Kirigami.FormData.label: "歌词附带信息："
            text: "显示翻译"
        }

        QQC2.CheckBox {
            id: showTransliterationCheck
            text: "显示音译 / 罗马音"
        }
    }
}
