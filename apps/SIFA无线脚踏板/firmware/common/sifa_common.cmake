# Shared SIFA sources for the Zephyr applications (transmitter and receiver).
set(SIFA_COMMON_DIR ${CMAKE_CURRENT_LIST_DIR})
target_include_directories(app PRIVATE ${SIFA_COMMON_DIR}/include ${SIFA_COMMON_DIR}/zephyr)
target_sources(app PRIVATE
  ${SIFA_COMMON_DIR}/src/util.c
  ${SIFA_COMMON_DIR}/src/hid.c
  ${SIFA_COMMON_DIR}/src/debounce.c
  ${SIFA_COMMON_DIR}/src/composer.c
  ${SIFA_COMMON_DIR}/src/config.c
  ${SIFA_COMMON_DIR}/src/engine.c
  ${SIFA_COMMON_DIR}/src/link.c
  ${SIFA_COMMON_DIR}/src/cp.c
  ${SIFA_COMMON_DIR}/src/pedal_cp.c
  ${SIFA_COMMON_DIR}/src/pair.c
  ${SIFA_COMMON_DIR}/src/pedal_link.c
  ${SIFA_COMMON_DIR}/src/rx_link.c
  ${SIFA_COMMON_DIR}/zephyr/sifa_crypto_psa.c
  ${SIFA_COMMON_DIR}/zephyr/sifa_store.c
  ${SIFA_COMMON_DIR}/zephyr/sifa_usb.c
)
