#include "hyplayer_audio.h"

#include <ctype.h>
#include <math.h>
#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define MA_NO_DECODING
#define MA_NO_ENCODING
#define MA_NO_ENGINE
#define MA_NO_NODE_GRAPH
#define MA_NO_RESOURCE_MANAGER
#define MA_NO_GENERATION
#define MINIAUDIO_IMPLEMENTATION
#include "third_party/miniaudio.h"

#include <libavcodec/avcodec.h>
#include <libavformat/avformat.h>
#include <libavutil/avutil.h>
#include <libavutil/channel_layout.h>
#include <libavutil/dict.h>
#include <libavutil/error.h>
#include <libavutil/log.h>
#include <libavutil/opt.h>
#include <libswresample/swresample.h>

static void set_err(char* err_buf, int32_t err_len, const char* fmt, ...)
{
    if (!err_buf || err_len <= 0)
        return;
    va_list args;
    va_start(args, fmt);
    vsnprintf(err_buf, (size_t)err_len, fmt, args);
    va_end(args);
}

static void set_av_err(char* err_buf, int32_t err_len, const char* op, int av_err)
{
    char av_msg[AV_ERROR_MAX_STRING_SIZE] = {0};
    av_strerror(av_err, av_msg, sizeof(av_msg));
    set_err(err_buf, err_len, "%s: %s (%d)", op, av_msg, av_err);
}

/* ============================================================================
 * Audio Output (miniaudio)
 * ============================================================================ */

struct hy_out {
    ma_context context;
    ma_device device;
    hy_audio_callback callback;
    void* user_data;
    int32_t sample_rate;
    int32_t channels;
    int context_initialized;
    int device_initialized;
};

static void hy_ma_data_callback(ma_device* pDevice, void* pOutput, const void* pInput, ma_uint32 frameCount)
{
    (void)pInput;
    hy_out* out = (hy_out*)pDevice->pUserData;
    if (!out || !out->callback) {
        if (pOutput && out) {
            memset(pOutput, 0, (size_t)frameCount * (size_t)out->channels * sizeof(float));
        }
        return;
    }

    out->callback(out->user_data, (float*)pOutput, frameCount);
}

static int parse_non_negative_int(const char* s, int32_t* out_val)
{
    if (!s || !*s)
        return 0;
    for (const char* p = s; *p; ++p) {
        if (!isdigit((unsigned char)*p))
            return 0;
    }
    long val = strtol(s, NULL, 10);
    if (val < 0 || val > 100000)
        return 0;
    *out_val = (int32_t)val;
    return 1;
}

HY_AUDIO_API hy_out* hy_out_create(
    int32_t sample_rate,
    int32_t channels,
    const char* device_id,
    hy_audio_callback callback,
    void* user_data,
    char* err_buf,
    int32_t err_len)
{
    if (!callback) {
        set_err(err_buf, err_len, "Audio callback must not be null.");
        return NULL;
    }

    hy_out* out = (hy_out*)calloc(1, sizeof(hy_out));
    if (!out) {
        set_err(err_buf, err_len, "Out of memory allocating audio output.");
        return NULL;
    }

    out->callback = callback;
    out->user_data = user_data;
    out->sample_rate = sample_rate > 0 ? sample_rate : 48000;
    out->channels = channels > 0 ? channels : 2;

    ma_context_config ctx_config = ma_context_config_init();
    ctx_config.pulse.pApplicationName = "HyPlayer";

    ma_result res = ma_context_init(NULL, 0, &ctx_config, &out->context);
    if (res != MA_SUCCESS) {
        set_err(err_buf, err_len, "Failed to initialize miniaudio context (%s).", ma_result_description(res));
        free(out);
        return NULL;
    }
    out->context_initialized = 1;

    ma_device_config config = ma_device_config_init(ma_device_type_playback);
    config.playback.format = ma_format_f32;
    config.playback.channels = (ma_uint32)out->channels;
    config.sampleRate = (ma_uint32)out->sample_rate;
    config.performanceProfile = ma_performance_profile_conservative;
    config.periodSizeInMilliseconds = 20;
    config.periods = 3;
    config.pulse.pStreamNamePlayback = "HyPlayer Playback";
    config.dataCallback = hy_ma_data_callback;
    config.pUserData = out;

    ma_device_id selected_id;
    int has_selected_id = 0;

    if (device_id && device_id[0] != '\0' && strcmp(device_id, "default") != 0) {
        ma_device_info* playback_infos = NULL;
        ma_uint32 playback_count = 0;
        if (ma_context_get_devices(&out->context, &playback_infos, &playback_count, NULL, NULL) == MA_SUCCESS &&
            playback_infos && playback_count > 0) {
            int32_t idx = -1;
            if (parse_non_negative_int(device_id, &idx)) {
                if ((ma_uint32)idx < playback_count) {
                    selected_id = playback_infos[idx].id;
                    has_selected_id = 1;
                }
            } else {
                for (ma_uint32 i = 0; i < playback_count; ++i) {
                    if (strcmp(playback_infos[i].name, device_id) == 0) {
                        selected_id = playback_infos[i].id;
                        has_selected_id = 1;
                        break;
                    }
                }
            }
        }
    }

    if (has_selected_id) {
        config.playback.pDeviceID = &selected_id;
    }

    res = ma_device_init(&out->context, &config, &out->device);
    if (res != MA_SUCCESS && has_selected_id) {
        /* Fallback to default device if configured device is no longer available. */
        config.playback.pDeviceID = NULL;
        res = ma_device_init(&out->context, &config, &out->device);
    }
    if (res != MA_SUCCESS && config.sampleRate != 48000) {
        /* Fallback to 48 kHz if hardware/backend rejects the requested source rate. */
        config.sampleRate = 48000;
        res = ma_device_init(&out->context, &config, &out->device);
    }
    if (res != MA_SUCCESS) {
        /* Final fallback: let backend pick native default sample rate. */
        config.sampleRate = 0;
        res = ma_device_init(&out->context, &config, &out->device);
    }

    if (res != MA_SUCCESS) {
        set_err(err_buf, err_len, "Failed to initialize miniaudio playback device (%s).", ma_result_description(res));
        ma_context_uninit(&out->context);
        free(out);
        return NULL;
    }

    out->device_initialized = 1;
    out->sample_rate = (int32_t)out->device.sampleRate;
    out->channels = (int32_t)out->device.playback.channels;
    return out;
}

HY_AUDIO_API int32_t hy_out_start(hy_out* out)
{
    if (!out || !out->device_initialized)
        return -1;
    return ma_device_start(&out->device) == MA_SUCCESS ? 0 : -1;
}

HY_AUDIO_API int32_t hy_out_stop(hy_out* out)
{
    if (!out || !out->device_initialized)
        return -1;
    return ma_device_stop(&out->device) == MA_SUCCESS ? 0 : -1;
}

HY_AUDIO_API int32_t hy_out_get_sample_rate(const hy_out* out)
{
    return out ? out->sample_rate : 0;
}

HY_AUDIO_API int32_t hy_out_get_channels(const hy_out* out)
{
    return out ? out->channels : 0;
}

HY_AUDIO_API void hy_out_destroy(hy_out* out)
{
    if (!out)
        return;
    if (out->device_initialized) {
        ma_device_uninit(&out->device);
        out->device_initialized = 0;
    }
    if (out->context_initialized) {
        ma_context_uninit(&out->context);
        out->context_initialized = 0;
    }
    free(out);
}

/* ============================================================================
 * Audio Decoder (FFmpeg libavformat / libavcodec / libswresample)
 * ============================================================================ */

struct hy_dec {
    AVFormatContext* fmt;
    AVCodecContext* codec;
    SwrContext* swr;
    AVPacket* pkt;
    AVFrame* frame;

    AVIOContext* avio;
    uint8_t* mem_data;
    int64_t mem_size;
    int64_t mem_pos;

    int stream_idx;
    int32_t target_sample_rate;
    int32_t target_channels;
    int32_t source_sample_rate;
    int32_t source_channels;
    int swr_in_rate;
    int swr_out_rate;
    int swr_in_fmt;
    AVChannelLayout swr_in_layout;
    double duration_seconds;

    int has_seek_target;
    double seeking_target_sec;
    int64_t skip_frames_after_seek;
    int eof_reached;
    int decoder_flushed;

    float* pending_pcm;
    int32_t pending_cap_frames;
    int32_t pending_offset_frames;
    int32_t pending_count_frames;
};

static int hy_mem_read(void* opaque, uint8_t* buf, int buf_size)
{
    hy_dec* dec = (hy_dec*)opaque;
    if (!dec || !dec->mem_data)
        return AVERROR_EOF;
    int64_t remaining = dec->mem_size - dec->mem_pos;
    if (remaining <= 0)
        return AVERROR_EOF;
    int to_read = buf_size;
    if ((int64_t)to_read > remaining)
        to_read = (int)remaining;
    memcpy(buf, dec->mem_data + dec->mem_pos, (size_t)to_read);
    dec->mem_pos += to_read;
    return to_read;
}

static int64_t hy_mem_seek(void* opaque, int64_t offset, int whence)
{
    hy_dec* dec = (hy_dec*)opaque;
    if (!dec)
        return AVERROR(EINVAL);
    if (whence == AVSEEK_SIZE)
        return dec->mem_size;

    int mode = whence & ~AVSEEK_FORCE;
    int64_t target = 0;
    if (mode == SEEK_SET) {
        target = offset;
    } else if (mode == SEEK_CUR) {
        target = dec->mem_pos + offset;
    } else if (mode == SEEK_END) {
        target = dec->mem_size + offset;
    } else {
        return AVERROR(EINVAL);
    }

    if (target < 0)
        target = 0;
    if (target > dec->mem_size)
        target = dec->mem_size;
    dec->mem_pos = target;
    return dec->mem_pos;
}

static int ensure_swr_initialized(
    hy_dec* dec,
    int in_rate,
    enum AVSampleFormat in_fmt,
    const AVChannelLayout* in_layout,
    char* err_buf,
    int32_t err_len)
{
    if (in_rate <= 0)
        in_rate = dec->source_sample_rate > 0 ? dec->source_sample_rate : 44100;
    if (in_fmt == AV_SAMPLE_FMT_NONE)
        in_fmt = AV_SAMPLE_FMT_FLTP;

    AVChannelLayout resolved_in = {0};
    if (in_layout && in_layout->nb_channels > 0) {
        av_channel_layout_copy(&resolved_in, in_layout);
    } else {
        av_channel_layout_default(&resolved_in, dec->source_channels > 0 ? dec->source_channels : 2);
    }

    if (dec->swr &&
        dec->swr_in_rate == in_rate &&
        dec->swr_out_rate == dec->target_sample_rate &&
        dec->swr_in_fmt == (int)in_fmt &&
        av_channel_layout_compare(&dec->swr_in_layout, &resolved_in) == 0) {
        av_channel_layout_uninit(&resolved_in);
        return 0;
    }

    if (dec->swr) {
        swr_free(&dec->swr);
    }
    av_channel_layout_uninit(&dec->swr_in_layout);

    AVChannelLayout out_layout = {0};
    av_channel_layout_default(&out_layout, dec->target_channels);

    int ret = swr_alloc_set_opts2(
        &dec->swr,
        &out_layout,
        AV_SAMPLE_FMT_FLT,
        dec->target_sample_rate,
        &resolved_in,
        in_fmt,
        in_rate,
        0,
        NULL);
    av_channel_layout_uninit(&out_layout);

    if (ret < 0 || !dec->swr) {
        av_channel_layout_uninit(&resolved_in);
        set_av_err(err_buf, err_len, "swr_alloc_set_opts2", ret);
        return ret < 0 ? ret : AVERROR(ENOMEM);
    }

    if (in_rate != dec->target_sample_rate) {
        /* Prefer SoXR VHQ when resampling is actually required (e.g. mixed-rate crossfade);
           fall back transparently to FFmpeg's built-in resampler if libsoxr is unavailable. */
        if (av_opt_set_int(dec->swr, "resampler", SWR_ENGINE_SOXR, 0) == 0) {
            av_opt_set_int(dec->swr, "precision", 28, 0);
        }
    }

    ret = swr_init(dec->swr);
    if (ret < 0 && in_rate != dec->target_sample_rate) {
        av_opt_set_int(dec->swr, "resampler", SWR_ENGINE_SWR, 0);
        ret = swr_init(dec->swr);
    }
    if (ret < 0) {
        av_channel_layout_uninit(&resolved_in);
        swr_free(&dec->swr);
        set_av_err(err_buf, err_len, "swr_init", ret);
        return ret;
    }

    dec->swr_in_rate = in_rate;
    dec->swr_out_rate = dec->target_sample_rate;
    dec->swr_in_fmt = (int)in_fmt;
    dec->swr_in_layout = resolved_in;
    return 0;
}

static int ensure_pending_capacity(hy_dec* dec, int32_t min_frames)
{
    if (min_frames <= dec->pending_cap_frames)
        return 0;
    int32_t new_cap = dec->pending_cap_frames > 0 ? dec->pending_cap_frames : 4096;
    while (new_cap < min_frames)
        new_cap *= 2;
    float* new_buf = (float*)realloc(dec->pending_pcm, (size_t)new_cap * (size_t)dec->target_channels * sizeof(float));
    if (!new_buf)
        return AVERROR(ENOMEM);
    dec->pending_pcm = new_buf;
    dec->pending_cap_frames = new_cap;
    return 0;
}

static int finalize_decoder_open(hy_dec* dec, char* err_buf, int32_t err_len)
{
    int ret = avformat_find_stream_info(dec->fmt, NULL);
    if (ret < 0) {
        set_av_err(err_buf, err_len, "avformat_find_stream_info", ret);
        return ret;
    }

    const AVCodec* codec_def = NULL;
    dec->stream_idx = av_find_best_stream(dec->fmt, AVMEDIA_TYPE_AUDIO, -1, -1, &codec_def, 0);
    if (dec->stream_idx < 0 || !codec_def) {
        set_av_err(err_buf, err_len, "av_find_best_stream(audio)", dec->stream_idx < 0 ? dec->stream_idx : AVERROR_DECODER_NOT_FOUND);
        return dec->stream_idx < 0 ? dec->stream_idx : AVERROR_DECODER_NOT_FOUND;
    }

    AVStream* stream = dec->fmt->streams[dec->stream_idx];
    dec->codec = avcodec_alloc_context3(codec_def);
    if (!dec->codec) {
        set_err(err_buf, err_len, "avcodec_alloc_context3 failed.");
        return AVERROR(ENOMEM);
    }

    ret = avcodec_parameters_to_context(dec->codec, stream->codecpar);
    if (ret < 0) {
        set_av_err(err_buf, err_len, "avcodec_parameters_to_context", ret);
        return ret;
    }

    dec->codec->pkt_timebase = stream->time_base;

    ret = avcodec_open2(dec->codec, codec_def, NULL);
    if (ret < 0) {
        set_av_err(err_buf, err_len, "avcodec_open2", ret);
        return ret;
    }

    dec->source_sample_rate = dec->codec->sample_rate > 0 ? dec->codec->sample_rate : 44100;
    dec->source_channels = dec->codec->ch_layout.nb_channels > 0 ? dec->codec->ch_layout.nb_channels : 2;
    if (dec->target_sample_rate <= 0)
        dec->target_sample_rate = dec->source_sample_rate;
    if (dec->target_channels <= 0)
        dec->target_channels = 2;

    if (stream->duration != AV_NOPTS_VALUE && stream->duration > 0) {
        dec->duration_seconds = (double)stream->duration * av_q2d(stream->time_base);
    } else if (dec->fmt->duration != AV_NOPTS_VALUE && dec->fmt->duration > 0) {
        dec->duration_seconds = (double)dec->fmt->duration / (double)AV_TIME_BASE;
    } else {
        dec->duration_seconds = 0.0;
    }

    ret = ensure_swr_initialized(
        dec,
        dec->source_sample_rate,
        dec->codec->sample_fmt,
        &dec->codec->ch_layout,
        err_buf,
        err_len);
    if (ret < 0)
        return ret;

    dec->pkt = av_packet_alloc();
    dec->frame = av_frame_alloc();
    if (!dec->pkt || !dec->frame) {
        set_err(err_buf, err_len, "Failed to allocate AVPacket/AVFrame.");
        return AVERROR(ENOMEM);
    }

    return 0;
}

static void init_ffmpeg_logging_once(void)
{
    static int initialized = 0;
    if (!initialized) {
        initialized = 1;
        av_log_set_level(AV_LOG_ERROR);
    }
}

HY_AUDIO_API hy_dec* hy_dec_open_uri(
    const char* uri,
    int32_t target_sample_rate,
    int32_t target_channels,
    char* err_buf,
    int32_t err_len)
{
    if (!uri || !*uri) {
        set_err(err_buf, err_len, "URI must not be empty.");
        return NULL;
    }

    init_ffmpeg_logging_once();

    hy_dec* dec = (hy_dec*)calloc(1, sizeof(hy_dec));
    if (!dec) {
        set_err(err_buf, err_len, "Out of memory allocating decoder.");
        return NULL;
    }
    dec->stream_idx = -1;
    dec->target_sample_rate = target_sample_rate > 0 ? target_sample_rate : 0;
    dec->target_channels = target_channels > 0 ? target_channels : 2;

    AVDictionary* opts = NULL;
    if (strncmp(uri, "http://", 7) == 0 || strncmp(uri, "https://", 8) == 0) {
        av_dict_set(&opts, "reconnect", "1", 0);
        av_dict_set(&opts, "reconnect_streamed", "1", 0);
        av_dict_set(&opts, "reconnect_delay_max", "5", 0);
        av_dict_set(&opts, "rw_timeout", "15000000", 0);
        av_dict_set(&opts, "user_agent", "HyPlayer/1.0", 0);
    }

    int ret = avformat_open_input(&dec->fmt, uri, NULL, &opts);
    av_dict_free(&opts);
    if (ret < 0) {
        set_av_err(err_buf, err_len, "avformat_open_input", ret);
        hy_dec_close(dec);
        return NULL;
    }

    if (finalize_decoder_open(dec, err_buf, err_len) < 0) {
        hy_dec_close(dec);
        return NULL;
    }

    return dec;
}

HY_AUDIO_API hy_dec* hy_dec_open_memory(
    const uint8_t* data,
    int64_t size,
    int32_t target_sample_rate,
    int32_t target_channels,
    char* err_buf,
    int32_t err_len)
{
    if (!data || size <= 0) {
        set_err(err_buf, err_len, "Memory buffer must not be empty.");
        return NULL;
    }

    init_ffmpeg_logging_once();

    hy_dec* dec = (hy_dec*)calloc(1, sizeof(hy_dec));
    if (!dec) {
        set_err(err_buf, err_len, "Out of memory allocating decoder.");
        return NULL;
    }
    dec->stream_idx = -1;
    dec->target_sample_rate = target_sample_rate > 0 ? target_sample_rate : 0;
    dec->target_channels = target_channels > 0 ? target_channels : 2;

    dec->mem_data = (uint8_t*)malloc((size_t)size);
    if (!dec->mem_data) {
        set_err(err_buf, err_len, "Out of memory copying memory audio buffer.");
        hy_dec_close(dec);
        return NULL;
    }
    memcpy(dec->mem_data, data, (size_t)size);
    dec->mem_size = size;
    dec->mem_pos = 0;

    const int avio_buf_size = 32768;
    uint8_t* avio_buf = (uint8_t*)av_malloc((size_t)avio_buf_size);
    if (!avio_buf) {
        set_err(err_buf, err_len, "Out of memory allocating AVIO buffer.");
        hy_dec_close(dec);
        return NULL;
    }

    dec->avio = avio_alloc_context(avio_buf, avio_buf_size, 0, dec, hy_mem_read, NULL, hy_mem_seek);
    if (!dec->avio) {
        av_free(avio_buf);
        set_err(err_buf, err_len, "avio_alloc_context failed.");
        hy_dec_close(dec);
        return NULL;
    }

    dec->fmt = avformat_alloc_context();
    if (!dec->fmt) {
        set_err(err_buf, err_len, "avformat_alloc_context failed.");
        hy_dec_close(dec);
        return NULL;
    }
    dec->fmt->pb = dec->avio;
    dec->fmt->flags |= AVFMT_FLAG_CUSTOM_IO;

    int ret = avformat_open_input(&dec->fmt, NULL, NULL, NULL);
    if (ret < 0) {
        set_av_err(err_buf, err_len, "avformat_open_input(memory)", ret);
        hy_dec_close(dec);
        return NULL;
    }

    if (finalize_decoder_open(dec, err_buf, err_len) < 0) {
        hy_dec_close(dec);
        return NULL;
    }

    return dec;
}

HY_AUDIO_API int32_t hy_dec_get_info(const hy_dec* dec, hy_dec_info* out_info)
{
    if (!dec || !out_info)
        return -1;
    out_info->duration_seconds = dec->duration_seconds;
    out_info->source_sample_rate = dec->source_sample_rate;
    out_info->source_channels = dec->source_channels;
    out_info->output_sample_rate = dec->target_sample_rate;
    out_info->output_channels = dec->target_channels;
    return 0;
}

HY_AUDIO_API int32_t hy_dec_set_output_sample_rate(hy_dec* dec, int32_t new_sample_rate)
{
    if (!dec || new_sample_rate <= 0)
        return -1;
    if (dec->target_sample_rate == new_sample_rate)
        return 0;

    dec->target_sample_rate = new_sample_rate;
    dec->pending_offset_frames = 0;
    dec->pending_count_frames = 0;

    int in_rate = dec->swr_in_rate > 0 ? dec->swr_in_rate : dec->source_sample_rate;
    enum AVSampleFormat in_fmt = dec->swr_in_fmt != 0 ? (enum AVSampleFormat)dec->swr_in_fmt : dec->codec->sample_fmt;
    const AVChannelLayout* in_layout = dec->swr_in_layout.nb_channels > 0 ? &dec->swr_in_layout : &dec->codec->ch_layout;
    return ensure_swr_initialized(dec, in_rate, in_fmt, in_layout, NULL, 0) < 0 ? -1 : 0;
}

static int resample_frame_into_pending(hy_dec* dec, AVFrame* frame)
{
    int ret = ensure_swr_initialized(
        dec,
        frame->sample_rate,
        (enum AVSampleFormat)frame->format,
        &frame->ch_layout,
        NULL,
        0);
    if (ret < 0)
        return ret;

    if (dec->has_seek_target) {
        dec->has_seek_target = 0;
        AVStream* stream = dec->fmt->streams[dec->stream_idx];
        int64_t pts = frame->best_effort_timestamp;
        if (pts != AV_NOPTS_VALUE) {
            int64_t base = stream->start_time != AV_NOPTS_VALUE ? stream->start_time : 0;
            double frame_sec = (double)(pts - base) * av_q2d(stream->time_base);
            if (frame_sec < dec->seeking_target_sec) {
                double delta = dec->seeking_target_sec - frame_sec;
                if (delta > 5.0)
                    delta = 5.0;
                dec->skip_frames_after_seek = (int64_t)llround(delta * (double)dec->target_sample_rate);
            }
        }
    }

    int64_t delay = swr_get_delay(dec->swr, dec->swr_in_rate);
    int32_t max_out = (int32_t)av_rescale_rnd(
        delay + frame->nb_samples,
        dec->target_sample_rate,
        dec->swr_in_rate,
        AV_ROUND_UP);
    if (max_out <= 0)
        return 0;

    ret = ensure_pending_capacity(dec, max_out);
    if (ret < 0)
        return ret;

    uint8_t* out_planes[1] = { (uint8_t*)dec->pending_pcm };
    int converted = swr_convert(
        dec->swr,
        out_planes,
        max_out,
        (const uint8_t**)frame->extended_data,
        frame->nb_samples);
    if (converted < 0)
        return converted;

    dec->pending_offset_frames = 0;
    dec->pending_count_frames = converted;
    return converted;
}

static int drain_swr_into_pending(hy_dec* dec)
{
    if (!dec->swr)
        return 0;
    int64_t delay = swr_get_delay(dec->swr, dec->target_sample_rate);
    int32_t max_out = (int32_t)(delay + 256);
    if (max_out <= 0)
        return 0;

    int ret = ensure_pending_capacity(dec, max_out);
    if (ret < 0)
        return ret;

    uint8_t* out_planes[1] = { (uint8_t*)dec->pending_pcm };
    int converted = swr_convert(dec->swr, out_planes, max_out, NULL, 0);
    if (converted < 0)
        return converted;

    dec->pending_offset_frames = 0;
    dec->pending_count_frames = converted;
    return converted;
}

HY_AUDIO_API int32_t hy_dec_read_frames(hy_dec* dec, float* out_pcm, int32_t max_frames)
{
    if (!dec || !out_pcm || max_frames <= 0)
        return -1;

    int32_t written = 0;
    int32_t channels = dec->target_channels;

    while (written < max_frames) {
        if (dec->pending_count_frames > 0) {
            if (dec->skip_frames_after_seek > 0) {
                int64_t to_skip = dec->skip_frames_after_seek;
                if (to_skip > dec->pending_count_frames)
                    to_skip = dec->pending_count_frames;
                dec->pending_offset_frames += (int32_t)to_skip;
                dec->pending_count_frames -= (int32_t)to_skip;
                dec->skip_frames_after_seek -= to_skip;
                continue;
            }

            int32_t avail = dec->pending_count_frames;
            int32_t need = max_frames - written;
            int32_t take = avail < need ? avail : need;
            memcpy(
                out_pcm + (size_t)written * (size_t)channels,
                dec->pending_pcm + (size_t)dec->pending_offset_frames * (size_t)channels,
                (size_t)take * (size_t)channels * sizeof(float));
            dec->pending_offset_frames += take;
            dec->pending_count_frames -= take;
            written += take;
            continue;
        }

        if (dec->eof_reached)
            break;

        int ret = avcodec_receive_frame(dec->codec, dec->frame);
        if (ret == 0) {
            int res = resample_frame_into_pending(dec, dec->frame);
            av_frame_unref(dec->frame);
            if (res < 0)
                return written > 0 ? written : -1;
            continue;
        }

        if (ret == AVERROR_EOF) {
            dec->eof_reached = 1;
            drain_swr_into_pending(dec);
            continue;
        }

        if (ret != AVERROR(EAGAIN)) {
            return written > 0 ? written : -1;
        }

        if (dec->decoder_flushed) {
            dec->eof_reached = 1;
            drain_swr_into_pending(dec);
            continue;
        }

        int read_ret = av_read_frame(dec->fmt, dec->pkt);
        if (read_ret < 0) {
            dec->decoder_flushed = 1;
            avcodec_send_packet(dec->codec, NULL);
            continue;
        }

        if (dec->pkt->stream_index == dec->stream_idx) {
            int send_ret = avcodec_send_packet(dec->codec, dec->pkt);
            av_packet_unref(dec->pkt);
            if (send_ret < 0 && send_ret != AVERROR(EAGAIN)) {
                /* Skip corrupt packet and continue decoding. */
                continue;
            }
        } else {
            av_packet_unref(dec->pkt);
        }
    }

    return written;
}

HY_AUDIO_API int32_t hy_dec_seek(hy_dec* dec, double seconds)
{
    if (!dec || !dec->fmt || !dec->codec || dec->stream_idx < 0)
        return -1;

    if (seconds < 0.0)
        seconds = 0.0;

    AVStream* stream = dec->fmt->streams[dec->stream_idx];
    int64_t base = stream->start_time != AV_NOPTS_VALUE ? stream->start_time : 0;
    int64_t target_ts = base + (int64_t)llround(seconds / av_q2d(stream->time_base));

    int ret = av_seek_frame(dec->fmt, dec->stream_idx, target_ts, AVSEEK_FLAG_BACKWARD);
    if (ret < 0) {
        int64_t fallback_ts = (int64_t)llround(seconds * (double)AV_TIME_BASE);
        ret = avformat_seek_file(dec->fmt, -1, INT64_MIN, fallback_ts, fallback_ts, AVSEEK_FLAG_BACKWARD);
        if (ret < 0)
            return -1;
    }

    avcodec_flush_buffers(dec->codec);
    if (dec->swr) {
        swr_init(dec->swr);
    }

    dec->pending_offset_frames = 0;
    dec->pending_count_frames = 0;
    dec->eof_reached = 0;
    dec->decoder_flushed = 0;
    dec->skip_frames_after_seek = 0;
    dec->seeking_target_sec = seconds;
    dec->has_seek_target = seconds > 0.001 ? 1 : 0;
    return 0;
}

HY_AUDIO_API void hy_dec_close(hy_dec* dec)
{
    if (!dec)
        return;

    if (dec->frame)
        av_frame_free(&dec->frame);
    if (dec->pkt)
        av_packet_free(&dec->pkt);
    if (dec->swr)
        swr_free(&dec->swr);
    av_channel_layout_uninit(&dec->swr_in_layout);
    if (dec->codec)
        avcodec_free_context(&dec->codec);
    if (dec->fmt)
        avformat_close_input(&dec->fmt);
    if (dec->avio) {
        av_freep(&dec->avio->buffer);
        avio_context_free(&dec->avio);
    }
    free(dec->mem_data);
    free(dec->pending_pcm);
    free(dec);
}
