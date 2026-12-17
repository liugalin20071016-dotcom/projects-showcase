# SIFA Wireless - USB receiver firmware
cmake_minimum_required(VERSION 3.20.0)

list(APPEND EXTRA_DTC_OVERLAY_FILE ${CMAKE_CURRENT_LIST_DIR}/../common/zephyr/sifa_usb.overlay)

find_package(Zephyr REQUIRED HINTS $ENV{ZEPHYR_BASE})
project(sifa_receiver)

target_sources(app PRIVATE src/main.c)
include(${CMAKE_CURRENT_LIST_DIR}/../common/sifa_common.cmake)
