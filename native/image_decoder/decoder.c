#include <stdint.h>
#include <stddef.h>
#include <string.h>
#include <png.h>
#include <turbojpeg.h>

/* ABI v1: top-first straight RGBA8, caller-owned output. No Unity or GPU API. */
__attribute__((visibility("default")))
int rx_decode(const uint8_t *src, size_t len, int format, int width, int height,
              uint8_t *out, size_t capacity) {
    if (!src || !out || !len || len > 4194304 || width <= 0 || height <= 0 ||
        width > 4096 || height > 4096 || (size_t)width * height > 921600 ||
        capacity < (size_t)width * height * 4) return 1;
    if (format == 2) {
        static const uint8_t end[12] = {0,0,0,0,73,69,78,68,174,66,96,130};
        if (len < 45 || memcmp(src + len - 12, end, 12)) return 2;
        png_image image;
        memset(&image, 0, sizeof(image)); image.version = PNG_IMAGE_VERSION;
        if (!png_image_begin_read_from_memory(&image, src, len)) { png_image_free(&image); return 2; }
        if (image.width != (unsigned)width || image.height != (unsigned)height) { png_image_free(&image); return 3; }
        image.format = PNG_FORMAT_RGBA;
        int ok = png_image_finish_read(&image, NULL, out, width * 4, NULL);
        png_image_free(&image);
        return ok ? 0 : 2;
    }
    if (format == 1) {
        tjhandle decoder = tj3Init(TJINIT_DECOMPRESS);
        if (!decoder) return 2;
        tj3Set(decoder, TJPARAM_STOPONWARNING, 1);
        tj3Set(decoder, TJPARAM_MAXMEMORY, 16);
        int result = 2;
        if (!tj3DecompressHeader(decoder, src, len)) {
            if (tj3Get(decoder, TJPARAM_JPEGWIDTH) != width || tj3Get(decoder, TJPARAM_JPEGHEIGHT) != height) result = 3;
            else if (!tj3Decompress8(decoder, src, len, out, width * 4, TJPF_RGBA)) result = 0;
        }
        tj3Destroy(decoder);
        return result;
    }
    return 1;
}
