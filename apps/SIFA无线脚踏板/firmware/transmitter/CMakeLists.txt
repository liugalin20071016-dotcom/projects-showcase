# SIFA Wireless - pedal (transmitter) firmware
cmake_minimum_required(VERSION 3.20.0)

# USB HID instances shared with the receiver (keyboard + vendor config interface)
list(APPEND EXTRA_DTC_OVERLAY_FILE ${CMAKE_CURRENT_LIST_DIR}/../common/zephyr/sifa_usb.overlay)

find_package(Zephyr REQUIRED HINTS $ENV{ZEPHYR_BASE})
project(sifa_pedal)

target_sources(app PRIVATE
  src/main.c
  src/esb_link.c
  src/ble_hid.c
  src/battery.c
  src/leds.c
)
include(${CMAKE_CURRENT_LIST_DIR}/../common/sifa_common.cmake)
