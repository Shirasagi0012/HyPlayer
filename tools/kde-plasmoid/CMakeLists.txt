cmake_minimum_required(VERSION 3.22)
project(HyPlayerKdePlasmoid LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_AUTOMOC ON)

find_package(Qt6 REQUIRED COMPONENTS Core Gui Quick Qml)

add_library(hyplayerwidgetplugin SHARED
    plugin/plugin.cpp
    plugin/hyplayer_canvas_item.h
    plugin/hyplayer_canvas_item.cpp
)

target_link_libraries(hyplayerwidgetplugin PRIVATE
    Qt6::Core
    Qt6::Gui
    Qt6::Quick
    Qt6::Qml
)

set_target_properties(hyplayerwidgetplugin PROPERTIES
    PREFIX "lib"
    OUTPUT_NAME "hyplayerwidgetplugin"
)

find_program(QT6_QSB NAMES qsb HINTS /usr/lib/qt6/bin /usr/lib64/qt6/bin REQUIRED)

set(BOUNDLESS_FADE_SRC "${CMAKE_CURRENT_SOURCE_DIR}/shaders/boundless_fade.frag")
set(BOUNDLESS_FADE_QSB "${CMAKE_CURRENT_BINARY_DIR}/boundless_fade.frag.qsb")

add_custom_command(
    OUTPUT "${BOUNDLESS_FADE_QSB}"
    COMMAND "${QT6_QSB}" --qt6 -o "${BOUNDLESS_FADE_QSB}" "${BOUNDLESS_FADE_SRC}"
    DEPENDS "${BOUNDLESS_FADE_SRC}"
    COMMENT "Baking boundless_fade.frag.qsb"
)

add_custom_target(hyplayerwidgetshaders ALL DEPENDS "${BOUNDLESS_FADE_QSB}")
