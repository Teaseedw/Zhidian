/* Exact squared distance to the nearest zero in a row-major binary mask.
 * The caller owns all buffers and checks h*h + w*w <= INT32_MAX.
 * No allocation, global state, or floating-point arithmetic here.
 */
#include <stdint.h>

__declspec(dllexport) void distance_squared(const uint8_t *mask, int h, int w,
                                           int32_t *out, int32_t *scratch)
{
    int32_t *below = scratch, *sites = below + w;
    int32_t *cost = sites + w, *start = cost + w;
    /* Vertical scan. A distance >= h means this column has no site. */
    for (int x = 0; x < w; ++x) {
        out[x] = mask[x] ? h : 0;
        below[x] = h;
    }
    for (int y = 1; y < h; ++y) {
        int i = y * w;
        for (int x = 0; x < w; ++x)
            out[i+x] = mask[i+x] ? out[i+x-w] + 1 : 0;
    }

    for (int y = h-1; y >= 0; --y) {
        int32_t *row = out + y*w;
        int n = 0;
        for (int x = 0; x < w; ++x) {
            below[x] = row[x] ? below[x]+1 : 0;
            int d = row[x] < below[x] ? row[x] : below[x];
            if (d >= h) continue;

            /* Each column contributes (t-x)^2 + d^2. Keep the lower
             * envelope in increasing order of its first winning pixel.
             * Either site gives the same squared distance at a tie. */
            int c = x*x + d*d;
            int first = 0;
            while (n) {
                int delta = c - cost[n-1];
                first = delta <= 0 ? 0 : delta / (2*(x-sites[n-1])) + 1;
                if (first > start[n-1]) break;
                --n;
            }
            if (first >= w) continue;
            sites[n] = x;
            cost[n] = c;
            start[n++] = first;
        }
        if (!n) {
            /* Match SciPy's virtual site at (-1, 0) for an all-true mask. */
            for (int x = 0; x < w; ++x) row[x] = (y+1)*(y+1) + x*x;
            continue;
        }
        int end = w;
        while (n) {
            --n;
            int site = sites[n], dy2 = cost[n] - site*site;
            for (int x = start[n]; x < end; ++x)
                row[x] = (x-site)*(x-site) + dy2;
            end = start[n];
        }
    }
}
