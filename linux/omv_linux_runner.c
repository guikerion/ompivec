#define _GNU_SOURCE
#include <stdio.h>
#include <stdlib.h>
#include <stdint.h>
#include <string.h>
#include <math.h>
#include <fcntl.h>
#include <unistd.h>
#include <sys/mman.h>
#include <sys/stat.h>
#include <sys/wait.h>
#include <time.h>
#include <pthread.h>
#ifdef __AVX2__
#include <immintrin.h>
#endif
#include <X11/Xlib.h>
#include <X11/keysym.h>
#include <GL/gl.h>
#include <GL/glx.h>

typedef GLuint (*PFN_glCreateShader)(GLenum); typedef void (*PFN_glShaderSource)(GLuint,GLsizei,const char**,const GLint*);
typedef void (*PFN_glCompileShader)(GLuint); typedef void (*PFN_glGetShaderiv)(GLuint,GLenum,GLint*);
typedef void (*PFN_glGetShaderInfoLog)(GLuint,GLsizei,GLsizei*,char*); typedef GLuint (*PFN_glCreateProgram)(void);
typedef void (*PFN_glAttachShader)(GLuint,GLuint); typedef void (*PFN_glLinkProgram)(GLuint); typedef void (*PFN_glUseProgram)(GLuint);
typedef GLint (*PFN_glGetUniformLocation)(GLuint,const char*); typedef void (*PFN_glUniform1f)(GLint,GLfloat);
typedef void (*PFN_glUniform2f)(GLint,GLfloat,GLfloat); typedef void (*PFN_glUniform4f)(GLint,GLfloat,GLfloat,GLfloat,GLfloat);
typedef void (*PFN_glXSwapIntervalEXT)(Display*,GLXDrawable,int);

static uint64_t now_us(void){ struct timespec ts; clock_gettime(CLOCK_MONOTONIC,&ts); return (uint64_t)ts.tv_sec*1000000ULL+(uint64_t)(ts.tv_nsec/1000ULL); }
static uint32_t rd32(const uint8_t *p){ uint32_t v; memcpy(&v,p,4); return v; }
static uint64_t fnv64(const char *s){ uint64_t h=14695981039346656037ULL; while(*s){ h^=(uint8_t)*s++; h*=1099511628211ULL; } return h; }

static char *omlz_decompress(const uint8_t *src, uint32_t comp_sz, uint32_t orig_sz, uint64_t key, int enc){
    if(!src||comp_sz<8||orig_sz>64u*1024u*1024u) return NULL; uint8_t *tmp=(uint8_t*)malloc(comp_sz); if(!tmp) return NULL; memcpy(tmp,src,comp_sz);
    if(enc) for(uint32_t i=0;i<comp_sz;i++) tmp[i]^=(uint8_t)((key>>((i&7)*8))&0xFFu);
    char *out=(char*)malloc((size_t)orig_sz+1); if(!out){ free(tmp); return NULL; }
    uint32_t si=8, di=0;
    while(si<comp_sz && di<orig_sz){
        uint8_t tag=tmp[si++]; if(!tag) continue;
        if(!(tag&0x80)){ uint32_t ln=tag; while(ln-- && si<comp_sz && di<orig_sz) out[di++]=(char)tmp[si++]; }
        else { uint32_t ln=tag&0x7F; if(si+2>comp_sz) break; uint32_t dist=(uint32_t)tmp[si]|((uint32_t)tmp[si+1]<<8); si+=2; if(!dist||dist>di) break; while(ln-- && di<orig_sz){ out[di]=out[di-dist]; di++; } }
    }
    out[di]='\0'; free(tmp); return out;
}

static uint32_t omv_crc32(const uint8_t *d, uint32_t n){ uint32_t c=0xFFFFFFFFu; for(uint32_t i=0;i<n;i++){ c^=d[i]; for(int k=0;k<8;k++) c=(c&1)?((c>>1)^0xEDB88320u):(c>>1); } return ~c; }
static void play_async(double freq, int ms){
    if(ms<=0||ms>10000) return;
    while(waitpid(-1,NULL,WNOHANG)>0){}
    int pfd[2]; if(pipe(pfd)!=0) return;
    if(fork()==0){ close(pfd[1]); dup2(pfd[0],STDIN_FILENO); close(pfd[0]); execlp("aplay","aplay","-q","-f","S16_LE","-r","44100","-c","1",(char*)NULL); _exit(0); }
    close(pfd[0]); int n=(ms*44100)/1000; int16_t *pcm=(int16_t*)malloc((size_t)n*2);
    if(pcm){ for(int i=0;i<n;i++) pcm[i]=(int16_t)(sin(6.28318530718*freq*i/44100.0)*(1.0-(double)i/n)*12000.0); ssize_t w=write(pfd[1],pcm,(size_t)n*2); (void)w; free(pcm); }
    close(pfd[1]);
}

static int g_threads = 4;
static float A[128*128] __attribute__((aligned(64))), B[128*128] __attribute__((aligned(64))), C[128*128] __attribute__((aligned(64)));
static void *ai_worker(void *arg){
    int rows=128/g_threads; int r0=((int)(intptr_t)arg)*rows, r1=r0+rows;
    for(int it=0;it<500;it++){
#ifdef __AVX2__
        for(int i=r0;i<r1;i+=4) for(int j=0;j<128;j+=16){
            __m256 c00=_mm256_setzero_ps(),c01=_mm256_setzero_ps(),c10=_mm256_setzero_ps(),c11=_mm256_setzero_ps(),c20=_mm256_setzero_ps(),c21=_mm256_setzero_ps(),c30=_mm256_setzero_ps(),c31=_mm256_setzero_ps();
            for(int k=0;k<128;k++){
                __m256 b0=_mm256_load_ps(&B[k*128+j]),b1=_mm256_load_ps(&B[k*128+j+8]);
                __m256 a0=_mm256_broadcast_ss(&A[(i+0)*128+k]),a1=_mm256_broadcast_ss(&A[(i+1)*128+k]),a2=_mm256_broadcast_ss(&A[(i+2)*128+k]),a3=_mm256_broadcast_ss(&A[(i+3)*128+k]);
#ifdef __FMA__
                c00=_mm256_fmadd_ps(a0,b0,c00);c01=_mm256_fmadd_ps(a0,b1,c01);c10=_mm256_fmadd_ps(a1,b0,c10);c11=_mm256_fmadd_ps(a1,b1,c11);
                c20=_mm256_fmadd_ps(a2,b0,c20);c21=_mm256_fmadd_ps(a2,b1,c21);c30=_mm256_fmadd_ps(a3,b0,c30);c31=_mm256_fmadd_ps(a3,b1,c31);
#else
                c00=_mm256_add_ps(c00,_mm256_mul_ps(a0,b0));c01=_mm256_add_ps(c01,_mm256_mul_ps(a0,b1));c10=_mm256_add_ps(c10,_mm256_mul_ps(a1,b0));c11=_mm256_add_ps(c11,_mm256_mul_ps(a1,b1));
                c20=_mm256_add_ps(c20,_mm256_mul_ps(a2,b0));c21=_mm256_add_ps(c21,_mm256_mul_ps(a2,b1));c30=_mm256_add_ps(c30,_mm256_mul_ps(a3,b0));c31=_mm256_add_ps(c31,_mm256_mul_ps(a3,b1));
#endif
            }
            _mm256_store_ps(&C[(i+0)*128+j],c00);_mm256_store_ps(&C[(i+0)*128+j+8],c01);_mm256_store_ps(&C[(i+1)*128+j],c10);_mm256_store_ps(&C[(i+1)*128+j+8],c11);
            _mm256_store_ps(&C[(i+2)*128+j],c20);_mm256_store_ps(&C[(i+2)*128+j+8],c21);_mm256_store_ps(&C[(i+3)*128+j],c30);_mm256_store_ps(&C[(i+3)*128+j+8],c31);
        }
#else
        for(int i=r0;i<r1;i++){ for(int j=0;j<128;j++) C[i*128+j]=0; for(int k=0;k<128;k++){ float a=A[i*128+k]; for(int j=0;j<128;j++) C[i*128+j]+=a*B[k*128+j]; } }
#endif
    }
    return NULL;
}

static void run_bench(const char *path,const uint8_t *map,uint32_t orig_sz,uint32_t sh_off,uint32_t cmp_sz,uint64_t key,int enc){
    uint64_t t0=now_us(); char *sh=omlz_decompress(map+sh_off,cmp_sz,orig_sz,key,enc); uint64_t omc_us=now_us()-t0; free(sh);
    for(int i=0;i<128*128;i++){ A[i]=0.5f; B[i]=0.25f; }
    pthread_t th[16]; t0=now_us(); for(int t=0;t<g_threads;t++) pthread_create(&th[t],NULL,ai_worker,(void*)(intptr_t)t); for(int t=0;t<g_threads;t++) pthread_join(th[t],NULL);
    uint64_t ai_us=now_us()-t0; if(!ai_us) ai_us=1;
    float *src=(float*)aligned_alloc(64,1<<20), *dst=(float*)aligned_alloc(64,1<<20); if(!src||!dst){ free(src); free(dst); return; } memset(src,1,1<<20); memset(dst,0,1<<20);
    t0=now_us(); for(int p=0;p<512;p++){
#ifdef __AVX2__
        for(size_t o=0;o<(1<<18);o+=64){ _mm_prefetch((const char*)(src+o+128),_MM_HINT_NTA); _mm256_stream_ps(dst+o,_mm256_load_ps(src+o)); _mm256_stream_ps(dst+o+8,_mm256_load_ps(src+o+8)); _mm256_stream_ps(dst+o+16,_mm256_load_ps(src+o+16)); _mm256_stream_ps(dst+o+24,_mm256_load_ps(src+o+24)); _mm256_stream_ps(dst+o+32,_mm256_load_ps(src+o+32)); _mm256_stream_ps(dst+o+40,_mm256_load_ps(src+o+40)); _mm256_stream_ps(dst+o+48,_mm256_load_ps(src+o+48)); _mm256_stream_ps(dst+o+56,_mm256_load_ps(src+o+56)); } _mm_sfence();
#else
        memcpy(dst,src,1<<20);
#endif
    } uint64_t ram_us=now_us()-t0; if(!ram_us) ram_us=1;
    t0=now_us(); int dfd=open("/tmp/_omv_disk.tmp",O_CREAT|O_WRONLY|O_TRUNC,0644);
    if(dfd>=0){ for(int i=0;i<16;i++){ssize_t w=write(dfd,src,1<<20);(void)w;} close(dfd); dfd=open("/tmp/_omv_disk.tmp",O_RDONLY); if(dfd>=0){ for(int i=0;i<16;i++){ssize_t r=read(dfd,dst,1<<20);(void)r;} close(dfd); } unlink("/tmp/_omv_disk.tmp"); }
    uint64_t dsk_us=now_us()-t0; if(!dsk_us) dsk_us=1; free(src); free(dst);
    printf("ompivec 2.2.1 Linux: %s\n  OMLZ: %uB->%uB (%llu us)\n  AI %dT AVX2+FMA3: %.2f GFLOP/s\n  RAM NTA: %.2f GB/s\n  Disk 32MB R+W: %.2f MB/s\n",path,orig_sz,cmp_sz,(unsigned long long)omc_us,g_threads,(2.0*128*128*128*500)/((double)ai_us*1000.0),1000000.0/(double)ram_us,32000000.0/(double)dsk_us);
}

int main(int argc, char **argv){
    if(argc<2){ fprintf(stderr,"usage: %s <file.omc> [--bench] [--threads N] [--key pass]\n",argv[0]); return 1; }
    long nc=sysconf(_SC_NPROCESSORS_ONLN); int th=1; while(th*2<=nc&&th*2<=16)th*=2; const char *et=getenv("OMV_THREADS"); if(et&&atoi(et)>0){ int tv=atoi(et), p=1; while(p*2<=tv&&p*2<=16)p*=2; th=p; } g_threads=th; int bench=0; const char *pass=""; for(int i=2;i<argc;i++){ if(!strcmp(argv[i],"--bench")) bench=1; else if(!strcmp(argv[i],"--key")&&i+1<argc) pass=argv[++i]; else if(!strcmp(argv[i],"--threads")&&i+1<argc){ int v=atoi(argv[++i]); int p=1; while(p*2<=v&&p*2<=16)p*=2; g_threads=p; } }
    int fd=open(argv[1],O_RDONLY); if(fd<0){ perror("open"); return 1; }
    struct stat st; if(fstat(fd,&st)!=0||st.st_size<44){ fprintf(stderr,"Invalid OMCV\n"); close(fd); return 1; } const uint8_t *map=(const uint8_t*)mmap(NULL,(size_t)st.st_size,PROT_READ,MAP_PRIVATE,fd,0);
    if(map==MAP_FAILED){ perror("mmap"); close(fd); return 1; } madvise((void*)map,(size_t)st.st_size,MADV_SEQUENTIAL);
    if(memcmp(map,"OMCV",4)){ fprintf(stderr,"Invalid OMCV\n"); munmap((void*)map,(size_t)st.st_size); close(fd); return 1; }
    uint32_t ver=rd32(map+4),orig=rd32(map+20),sh_off=rd32(map+24),cmp=rd32(map+28),exp_crc=rd32(map+40); if(cmp<8||orig>64u*1024u*1024u||sh_off>(uint32_t)st.st_size||cmp>(uint32_t)st.st_size-sh_off){ fprintf(stderr,"Corrupt OMCV bounds\n"); munmap((void*)map,(size_t)st.st_size); close(fd); return 1; }
    int enc=(ver>=3&&(rd32(map+8)&0x10)); uint64_t key=enc?fnv64(pass):0;
    if(bench){ run_bench(argv[1],map,orig,sh_off,cmp,key,enc); munmap((void*)map,(size_t)st.st_size); close(fd); return 0; }
    char *fs_src=omlz_decompress(map+sh_off,cmp,orig,key,enc); munmap((void*)map,(size_t)st.st_size); close(fd); if(!fs_src) return 1;
    if(exp_crc && omv_crc32((const uint8_t*)fs_src,(uint32_t)strlen(fs_src))!=exp_crc){ fprintf(stderr,"OMCV CRC32 mismatch\n"); free(fs_src); return 1; }
    Display *dpy=XOpenDisplay(NULL); if(!dpy){ fprintf(stderr,"No X11 DISPLAY\n"); free(fs_src); return 1; }
    int att[]={GLX_RGBA,GLX_DEPTH_SIZE,24,GLX_DOUBLEBUFFER,None}; XVisualInfo *vi=glXChooseVisual(dpy,0,att); if(!vi){ free(fs_src); XCloseDisplay(dpy); return 1; }
    Window root=DefaultRootWindow(dpy); XSetWindowAttributes swa; memset(&swa,0,sizeof(swa)); swa.colormap=XCreateColormap(dpy,root,vi->visual,AllocNone);
    swa.event_mask=ExposureMask|KeyPressMask|KeyReleaseMask|PointerMotionMask|StructureNotifyMask;
    int ww=720,wh=420; Window win=XCreateWindow(dpy,root,0,0,ww,wh,0,vi->depth,InputOutput,vi->visual,CWColormap|CWEventMask,&swa);
    Atom wm_del=XInternAtom(dpy,"WM_DELETE_WINDOW",False); XSetWMProtocols(dpy,win,&wm_del,1); XMapWindow(dpy,win); XStoreName(dpy,win,"ompivec (Linux)");
    GLXContext ctx=glXCreateContext(dpy,vi,NULL,GL_TRUE); glXMakeCurrent(dpy,win,ctx);
    #define LG(n) PFN_##n p_##n=(PFN_##n)glXGetProcAddress((const GLubyte*)#n)
    LG(glCreateShader);LG(glShaderSource);LG(glCompileShader);LG(glGetShaderiv);LG(glGetShaderInfoLog);LG(glCreateProgram);LG(glAttachShader);LG(glLinkProgram);LG(glUseProgram);LG(glGetUniformLocation);LG(glUniform1f);LG(glUniform2f);LG(glUniform4f);
    PFN_glXSwapIntervalEXT p_swap=(PFN_glXSwapIntervalEXT)glXGetProcAddress((const GLubyte*)"glXSwapIntervalEXT"); const char *ev=getenv("OMV_VSYNC"); int vs=(ev&&(!strcmp(ev,"1")||!strcmp(ev,"on")))?1:0; if(p_swap) p_swap(dpy,win,vs);
    const char *vss="#version 120\nvoid main(){gl_Position=gl_Vertex;}\n"; GLuint vsh=p_glCreateShader(GL_VERTEX_SHADER); p_glShaderSource(vsh,1,&vss,NULL); p_glCompileShader(vsh);
    GLuint fsh=p_glCreateShader(GL_FRAGMENT_SHADER); const char *fptr=fs_src; p_glShaderSource(fsh,1,&fptr,NULL); p_glCompileShader(fsh);
    GLint ok_sh=0; p_glGetShaderiv(fsh,GL_COMPILE_STATUS,&ok_sh); if(!ok_sh){ char logb[1024]; GLsizei ll=0; p_glGetShaderInfoLog(fsh,1023,&ll,logb); logb[ll]=0; fprintf(stderr,"shader error: %s\n",logb); }
    XFree(vi);
    GLuint prog=p_glCreateProgram(); p_glAttachShader(prog,vsh); p_glAttachShader(prog,fsh); p_glLinkProgram(prog);
    GLint ut=p_glGetUniformLocation(prog,"u_time"),ur=p_glGetUniformLocation(prog,"u_res"),um=p_glGetUniformLocation(prog,"u_mouse"),up=p_glGetUniformLocation(prog,"u_params");
    uint64_t t0=now_us(),ft0=t0; int fr=0,run=1; float mx=360,my=210,fov=1.45f,bnc=3; char title[128];
    while(run){
        while(XPending(dpy)){ XEvent ev; XNextEvent(dpy,&ev);
            if(ev.type==ClientMessage&&(Atom)ev.xclient.data.l[0]==wm_del) run=0;
            else if(ev.type==ConfigureNotify){ ww=ev.xconfigure.width; wh=ev.xconfigure.height; glViewport(0,0,ww,wh); }
            else if(ev.type==MotionNotify){ mx=(float)ev.xmotion.x; my=(float)ev.xmotion.y; }
            else if(ev.type==KeyPress){ KeySym ks=XLookupKeysym(&ev.xkey,0); if(ks==XK_Escape)run=0; else if(ks==XK_q){fov-=0.08f;if(fov<0.65f)fov=0.65f;} else if(ks==XK_e){fov+=0.08f;if(fov>3.20f)fov=3.20f;} else if(ks==XK_z){bnc-=1;if(bnc<1)bnc=1;} else if(ks==XK_x){bnc+=1;if(bnc>4)bnc=4;} else if(ks==XK_v){vs=1-vs;if(p_swap)p_swap(dpy,win,vs);} else if(ks==XK_1)play_async(261.63,180); else if(ks==XK_2)play_async(329.63,180); else if(ks==XK_3)play_async(392.00,180); }
        }
        glClearColor(0.043f,0.055f,0.078f,1); glClear(GL_COLOR_BUFFER_BIT);
        p_glUseProgram(prog); p_glUniform1f(ut,(float)(now_us()-t0)/1e6f); p_glUniform2f(ur,(float)ww,(float)wh); p_glUniform2f(um,mx,my); p_glUniform4f(up,bnc,fov,1,1);
        glBegin(GL_TRIANGLES); glVertex2f(-1,-1);glVertex2f(1,-1);glVertex2f(1,1);glVertex2f(-1,-1);glVertex2f(1,1);glVertex2f(-1,1); glEnd();
        glXSwapBuffers(dpy,win); fr++; uint64_t now=now_us(); if(now-ft0>=250000ULL){ snprintf(title,128,"ompivec (Linux) | %d FPS | 1-3 Tone | VS:%d",(int)((fr*1000000ULL)/(now-ft0)),vs); XStoreName(dpy,win,title); fr=0; ft0=now; }
    }
    free(fs_src); glXMakeCurrent(dpy,None,NULL); glXDestroyContext(dpy,ctx); XDestroyWindow(dpy,win); XCloseDisplay(dpy); return 0;
}
