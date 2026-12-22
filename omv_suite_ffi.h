#pragma once
#include <stdint.h>
#include <stddef.h>
typedef struct { uint8_t *base; size_t cap, used; } omv_arena_t;
typedef struct { uint32_t hash; uint32_t pad; int64_t val; uint64_t rdtsc; } omv_event_t;
static inline void *omv_arena_alloc(omv_arena_t *a, size_t n) { n=(n+63u)&~63u; if(a->used+n>a->cap) return NULL; void *p=a->base+a->used; a->used+=n; return p; }
static inline void omv_arena_reset(omv_arena_t *a) { a->used = 0; }
static inline void omv_omc_crypt(uint8_t *b, size_t n, uint64_t k) { for(size_t i=0;i<n;i++) b[i]^=(uint8_t)((k>>((i&7)*8))&0xFFu); }
static inline uint32_t omv_crc32(const uint8_t *d, size_t n) { uint32_t c=0xFFFFFFFFu; for(size_t i=0;i<n;i++){ c^=d[i]; for(int k=0;k<8;k++) c=(c&1)?((c>>1)^0xEDB88320u):(c>>1); } return ~c; }
typedef struct { int vocab, dim, heads, layers; } omv_omv_ai_t;
#define OMV_OMV_AI_INIT { 10494, 128, 4, 2 }
