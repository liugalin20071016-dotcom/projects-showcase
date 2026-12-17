APP_STL := none
# 低于 API 28 的 AAudio 函数按弱符号链接，运行时用 __builtin_available 判断
APP_WEAK_API_DEFS := true
