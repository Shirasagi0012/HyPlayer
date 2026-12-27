#version 440

layout(location = 0) in vec2 qt_TexCoord0;
layout(location = 0) out vec4 fragColor;

layout(std140, binding = 0) uniform buf {
    mat4 qt_Matrix;
    float qt_Opacity;
};

layout(binding = 1) uniform sampler2D source;

void main() {
    vec4 c = texture(source, qt_TexCoord0);
    float t = clamp((qt_TexCoord0.x - 0.48) / 0.52, 0.0, 1.0);
    float eased = 0.5 * (1.0 - cos(3.14159265 * t));
    float alpha = 1.0 - eased;
    fragColor = c * (alpha * qt_Opacity);
}
