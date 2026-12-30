LOCAL_PATH := $(call my-dir)
include $(CLEAR_VARS)
LOCAL_MODULE := spirv_specialize
LOCAL_SRC_FILES := spirv_specialize.cpp
LOCAL_CPPFLAGS := -std=c++17 -fvisibility=hidden -O2
LOCAL_LDFLAGS := -Wl,--exclude-libs,ALL -Wl,-z,max-page-size=16384
LOCAL_STATIC_LIBRARIES := SPIRV-Tools-opt SPIRV-Tools
include $(BUILD_SHARED_LIBRARY)
include $(NDK_ROOT)/sources/third_party/shaderc/third_party/spirv-tools/Android.mk
