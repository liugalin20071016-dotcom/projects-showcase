LOCAL_PATH := $(call my-dir)

include $(CLEAR_VARS)
LOCAL_MODULE    := livemic
LOCAL_SRC_FILES := livemic.c dsp.c
LOCAL_CFLAGS    := -O2 -Wall -Werror=unguarded-availability
LOCAL_LDLIBS    := -laaudio -llog -lm
include $(BUILD_SHARED_LIBRARY)
