#ifndef HYPLAYER_AUDIO_H
#define HYPLAYER_AUDIO_H

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#if defined(_WIN32)
#define HY_AUDIO_API __declspec(dllexport)
#else
#define HY_AUDIO_API __attribute__((visibility("default")))
#endif

typedef struct hy_out hy_out;
typedef struct hy_dec hy_dec;

typedef void (*hy_audio_callback)(void* user_data, float* output, uint32_t frame_count);

typedef struct hy_dec_info {
    double duration_seconds;
    int32_t source_sample_rate;
    int32_t source_channels;
    int32_t output_sample_rate;
    int32_t output_channels;
} hy_dec_info;

/* Audio output (miniaudio) */
HY_AUDIO_API hy_out* hy_out_create(
    int32_t sample_rate,
    int32_t channels,
    const char* device_id,
    hy_audio_callback callback,
    void* user_data,
    char* err_buf,
    int32_t err_len);

HY_AUDIO_API int32_t hy_out_start(hy_out* out);
HY_AUDIO_API int32_t hy_out_stop(hy_out* out);
HY_AUDIO_API int32_t hy_out_get_sample_rate(const hy_out* out);
HY_AUDIO_API int32_t hy_out_get_channels(const hy_out* out);
HY_AUDIO_API void hy_out_destroy(hy_out* out);

/* Audio decoder (FFmpeg libavformat + libavcodec + libswresample) */
HY_AUDIO_API hy_dec* hy_dec_open_uri(
    const char* uri,
    int32_t target_sample_rate,
    int32_t target_channels,
    char* err_buf,
    int32_t err_len);

HY_AUDIO_API hy_dec* hy_dec_open_memory(
    const uint8_t* data,
    int64_t size,
    int32_t target_sample_rate,
    int32_t target_channels,
    char* err_buf,
    int32_t err_len);

HY_AUDIO_API int32_t hy_dec_get_info(const hy_dec* dec, hy_dec_info* out_info);
HY_AUDIO_API int32_t hy_dec_set_output_sample_rate(hy_dec* dec, int32_t new_sample_rate);
HY_AUDIO_API int32_t hy_dec_read_frames(hy_dec* dec, float* out_pcm, int32_t max_frames);
HY_AUDIO_API int32_t hy_dec_seek(hy_dec* dec, double seconds);
HY_AUDIO_API void hy_dec_close(hy_dec* dec);

#ifdef __cplusplus
}
#endif

#endif /* HYPLAYER_AUDIO_H */
