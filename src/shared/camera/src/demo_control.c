#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "ni_type.h"
#include "ni_debug.h"
#include "sv_api.h"

/* ------------------------------------------------------------
 * 功能表：把 -f 的名字映射到对应的函数
 * ------------------------------------------------------------ */
typedef NI_S32 (*set_func_t)(NI_S32);
typedef NI_S32 (*get_func_t)(NI_VOID *, NI_S32);

typedef enum {
    KIND_SERVER = 0,   /* 参数是字符串 IP */
    KIND_SET,          /* 参数为整数的设置类接口 */
    KIND_GET           /* 取图接口, -v 为缓冲区长度 */
} kind_t;

typedef struct {
    const char *name;   /* -f 后使用的名字 */
    kind_t      kind;
    union {
        set_func_t set;
        get_func_t get;
    } fn;
    const char *ext;    /* 取图时保存文件的扩展名 */
} func_entry_t;

static const func_entry_t g_funcs[] = {
    { "server",     KIND_SERVER, { .set = NULL },             NULL  },
    { "trigger",    KIND_SET,    { .set = sv_trigger },       NULL  },
    { "set_trigger",KIND_SET,    { .set = sv_set_trigger },   NULL  },
    { "light",      KIND_SET,    { .set = sv_set_light },     NULL  },
    { "contrast",   KIND_SET,    { .set = sv_set_contrast },  NULL  },
    { "saturation", KIND_SET,    { .set = sv_set_saturation },NULL  },
    { "again",      KIND_SET,    { .set = sv_set_again },     NULL  },
    { "dgain",      KIND_SET,    { .set = sv_set_dgain },     NULL  },
    { "exp_time",   KIND_SET,    { .set = sv_set_exp_time },  NULL  },
    { "max_exp",    KIND_SET,    { .set = sv_set_max_exp },   NULL  },
    { "bit_rate",   KIND_SET,    { .set = sv_set_bit_rate },  NULL  },
    { "frame_rate", KIND_SET,    { .set = sv_set_frame_rate },NULL  },
    { "gop",        KIND_SET,    { .set = sv_set_gop },       NULL  },
    { "width",      KIND_SET,    { .set = sv_set_width },     NULL  },
    { "height",     KIND_SET,    { .set = sv_set_height },    NULL  },
    { "jpeg",       KIND_GET,    { .get = sv_get_jpeg },      "jpg" },
    { "yuv",        KIND_GET,    { .get = sv_get_yuv },       "yuv" },
};

#define FUNC_COUNT (sizeof(g_funcs) / sizeof(g_funcs[0]))

static const func_entry_t *find_func(const char *name)
{
    size_t i;
    for (i = 0; i < FUNC_COUNT; i++) {
        if (strcmp(g_funcs[i].name, name) == 0)
            return &g_funcs[i];
    }
    return NULL;
}

/* ------------------------------------------------------------
 * 用法说明
 * ------------------------------------------------------------ */
static void usage(const char *prog)
{
    size_t i;
    printf("用法:\n");
    printf("  %s -s <ip>                          设置服务器 IP\n", prog);
    printf("  %s -f <func> -v <int>               设置类接口\n", prog);
    printf("  %s -f jpeg|yuv -v <len> [-o file]   取图并保存\n", prog);
    printf("  %s -s <ip> -f <func> -v <int>       可组合使用\n", prog);
    printf("\n可用的 -f 功能:\n");
    for (i = 0; i < FUNC_COUNT; i++)
        printf("  %-12s%s\n", g_funcs[i].name,
               g_funcs[i].kind == KIND_GET ? "  (取图, -v 为缓冲区长度)" : "");
}

/* 把字符串解析成整数，支持十进制和 0x 十六进制 */
static int parse_int(const char *s, NI_S32 *out)
{
    char *end = NULL;
    long v;
    if (!s || !*s) return -1;
    v = strtol(s, &end, 0);
    if (end == s || *end != '\0') return -1;
    *out = (NI_S32)v;
    return 0;
}

/* ------------------------------------------------------------
 * 取图处理
 * ------------------------------------------------------------ */
static int do_get_image(const func_entry_t *fe, NI_S32 len, const char *outfile)
{
    unsigned char *buf;
    NI_S32 ret;
    FILE *fp;
    char auto_name[64];
    const char *filename;
    size_t write_len;

    if (len <= 0) {
        fprintf(stderr, "错误: -v 指定的缓冲区长度必须大于 0\n");
        return -1;
    }

    buf = (unsigned char *)malloc((size_t)len);
    if (!buf) {
        fprintf(stderr, "错误: 内存分配失败 (%d 字节)\n", len);
        return -1;
    }
    memset(buf, 0, (size_t)len);

    ret = fe->fn.get((NI_VOID *)buf, len);
    printf("sv_get_%s 返回: %d\n", fe->name, ret);
    if (ret < 0) {
        fprintf(stderr, "错误: 取图失败, 返回 %d\n", ret);
        free(buf);
        return -1;
    }

    if (outfile && *outfile) {
        filename = outfile;
    } else {
        snprintf(auto_name, sizeof(auto_name), "sv_get_%s_out.%s",
                 fe->name, fe->ext);
        filename = auto_name;
    }

    /* 返回值为实际长度(常见约定); 若为 0 或超界则退化为写满整个缓冲区 */
    write_len = (ret > 0 && ret <= len) ? (size_t)ret : (size_t)len;

    fp = fopen(filename, "wb");
    if (!fp) {
        fprintf(stderr, "错误: 无法打开文件 %s\n", filename);
        free(buf);
        return -1;
    }
    fwrite(buf, 1, write_len, fp);
    fclose(fp);
    printf("已保存 %zu 字节到 %s\n", write_len, filename);
    free(buf);
    return 0;
}

/* ------------------------------------------------------------
 * 手动参数解析
 * 返回值: 0 表示解析成功, 非 0 表示出错(已打印错误信息)
 * ------------------------------------------------------------ */
typedef struct {
    const char *server_ip;
    const char *func_name;
    const char *value_str;
    const char *outfile;
} options_t;

static int parse_args(int argc, char *argv[], options_t *opt)
{
    int i;

    opt->server_ip  = NULL;
    opt->func_name  = NULL;
    opt->value_str  = NULL;
    opt->outfile    = NULL;

    for (i = 1; i < argc; i++) {
        const char *arg = argv[i];

        /* 要求参数必须是 -x 形式, 且后面跟一个值 */
        if (arg[0] != '-' || arg[1] == '\0' || arg[2] != '\0') {
            fprintf(stderr, "错误: 无法识别的参数 '%s'\n", arg);
            return -1;
        }

        if (i + 1 >= argc) {
            fprintf(stderr, "错误: 选项 %s 缺少参数值\n", arg);
            return -1;
        }
        /* 下一个参数看起来是另一个选项时也报错 */
        if (argv[i + 1][0] == '-' && argv[i + 1][1] != '\0') {
            fprintf(stderr, "错误: 选项 %s 缺少参数值\n", arg);
            return -1;
        }

        switch (arg[1]) {
        case 's': opt->server_ip = argv[++i]; break;
        case 'f': opt->func_name = argv[++i]; break;
        case 'v': opt->value_str = argv[++i]; break;
        case 'o': opt->outfile   = argv[++i]; break;
        case 'h':
            usage(argv[0]);
            exit(0);
        default:
            fprintf(stderr, "错误: 未知选项 '%s'\n", arg);
            return -1;
        }
    }
    return 0;
}

/* ------------------------------------------------------------
 * main
 * ------------------------------------------------------------ */
int main(int argc, char *argv[])
{
    options_t opt;
    NI_S32 value = 0;

    if (argc == 1) {
        usage(argv[0]);
        return 0;
    }

    if (parse_args(argc, argv, &opt) != 0) {
        usage(argv[0]);
        return 1;
    }

    if (!opt.server_ip && !opt.func_name) {
        fprintf(stderr, "错误: 至少要指定 -s 或 -f\n");
        usage(argv[0]);
        return 1;
    }

    /* 1. 先处理服务器 IP */
    if (opt.server_ip) {
        NI_S32 ret;
        if (opt.server_ip[0] == '\0') {
            fprintf(stderr, "错误: -s 的 IP 不能为空\n");
            return 1;
        }
        ret = sv_set_server((NI_CHAR *)opt.server_ip);
        printf("sv_set_server(\"%s\") 返回: %d\n", opt.server_ip, ret);
        if (ret < 0) {
            fprintf(stderr, "错误: 设置服务器失败\n");
            return 1;
        }
    }

    /* 2. 只设置了 IP，正常退出 */
    if (!opt.func_name)
        return 0;

    /* 3. 处理 -f 指定的功能 */
    {
        const func_entry_t *fe = find_func(opt.func_name);
        if (!fe) {
            fprintf(stderr, "错误: 未知功能 '%s'\n", opt.func_name);
            usage(argv[0]);
            return 1;
        }

        if (fe->kind == KIND_SERVER) {
            /* 兼容 -f server -v <ip> 的写法 */
            const char *ip = opt.value_str ? opt.value_str : opt.server_ip;
            NI_S32 ret;
            if (!ip || !*ip) {
                fprintf(stderr, "错误: -f server 需要 -v 提供 IP\n");
                return 1;
            }
            ret = sv_set_server((NI_CHAR *)ip);
            printf("sv_set_server(\"%s\") 返回: %d\n", ip, ret);
            return (ret < 0) ? 1 : 0;
        }

        /* 设置类和取图类都需要 -v */
        if (!opt.value_str) {
            fprintf(stderr, "错误: 功能 '%s' 需要 -v 参数\n", opt.func_name);
            return 1;
        }
        if (parse_int(opt.value_str, &value) != 0) {
            fprintf(stderr, "错误: -v '%s' 不是合法整数\n", opt.value_str);
            return 1;
        }

        if (fe->kind == KIND_GET) {
            return do_get_image(fe, value, opt.outfile) == 0 ? 0 : 1;
        } else {
            NI_S32 ret = fe->fn.set(value);
            printf("sv_set_%s(%d) 返回: %d\n", fe->name, value, ret);
            return (ret < 0) ? 1 : 0;
        }
    }
    return 0;
}

