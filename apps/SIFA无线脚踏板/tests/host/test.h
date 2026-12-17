#ifndef SIFA_TEST_H
#define SIFA_TEST_H
#include <stdio.h>

extern int g_checks, g_failures;
extern const char *g_test;

#define CHECK(c)                                                                         \
	do {                                                                             \
		g_checks++;                                                              \
		if (!(c)) {                                                              \
			g_failures++;                                                    \
			printf("  FAIL %s:%d [%s] %s\n", __FILE__, __LINE__, g_test, #c); \
		}                                                                        \
	} while (0)

#define CHECK_EQ(a, b)                                                                   \
	do {                                                                             \
		long long _a = (long long)(a), _b = (long long)(b);                      \
		g_checks++;                                                              \
		if (_a != _b) {                                                          \
			g_failures++;                                                    \
			printf("  FAIL %s:%d [%s] %s == %s (%lld != %lld)\n", __FILE__,  \
			       __LINE__, g_test, #a, #b, _a, _b);                        \
		}                                                                        \
	} while (0)

#define RUN(fn)                                                                          \
	do {                                                                             \
		int _f = g_failures;                                                     \
		g_test = #fn;                                                            \
		fn();                                                                    \
		printf("%s %s\n", g_failures == _f ? "PASS" : "FAIL", #fn);              \
	} while (0)

#endif
