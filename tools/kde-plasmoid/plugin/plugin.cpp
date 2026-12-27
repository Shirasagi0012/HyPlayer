#include "hyplayer_canvas_item.h"

#include <QQmlExtensionPlugin>
#include <qqml.h>

class HyPlayerWidgetPlugin : public QQmlExtensionPlugin
{
    Q_OBJECT
    Q_PLUGIN_METADATA(IID QQmlExtensionInterface_iid)

public:
    void registerTypes(const char *uri) override
    {
        qmlRegisterType<HyPlayerCanvasItem>(uri, 1, 0, "HyPlayerCanvas");
    }
};

#include "plugin.moc"
