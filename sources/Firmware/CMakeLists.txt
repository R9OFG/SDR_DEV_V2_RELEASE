cmake_minimum_required(VERSION 3.20)

project(SDR_DEV_V2 C ASM)

set(CMAKE_C_STANDARD 11)
set(CMAKE_C_STANDARD_REQUIRED ON)
set(CMAKE_C_EXTENSIONS ON)

if(NOT CMAKE_BUILD_TYPE)
  set(CMAKE_BUILD_TYPE Release CACHE STRING "Build type" FORCE)
endif()

#--------------------------------------------------------------------+
# MCU / compiler flags
#--------------------------------------------------------------------+
set(MCU_FLAGS
  -mcpu=cortex-m7
  -mthumb
  -mfpu=fpv5-d16
  -mfloat-abi=hard
)

add_compile_options(
  ${MCU_FLAGS}
  -fdata-sections
  -ffunction-sections
)

set(CMAKE_C_FLAGS_DEBUG   "-Og -g3")
set(CMAKE_C_FLAGS_RELEASE "-Ofast")
set(CMAKE_ASM_FLAGS_DEBUG "-g3")
set(CMAKE_ASM_FLAGS_RELEASE "")

#--------------------------------------------------------------------+
# Sources
#--------------------------------------------------------------------+
file(GLOB_RECURSE CORE_SOURCES CONFIGURE_DEPENDS "Core/Src/*.c")
file(GLOB         HAL_SOURCES  CONFIGURE_DEPENDS "Drivers/STM32H7xx_HAL_Driver/Src/*.c")
file(GLOB_RECURSE DSP_SOURCES  CONFIGURE_DEPENDS "Drivers/CMSIS_DSP/Source/*.c")
file(GLOB_RECURSE TUSB_SOURCES CONFIGURE_DEPENDS "TinyUSB/src/*.c")

set(SOURCES
  ${CORE_SOURCES}
  ${HAL_SOURCES}
  ${DSP_SOURCES}
  ${TUSB_SOURCES}
  TinyUSB/usb_descriptors.c
  Core/Startup/startup_stm32h723zgtx.s
)

add_executable(SDR_DEV_V2 ${SOURCES})

set_target_properties(SDR_DEV_V2 PROPERTIES
  SUFFIX ".elf"
  OUTPUT_NAME "SDR_DEV_V2"
)

#--------------------------------------------------------------------+
# Defines / include paths
#--------------------------------------------------------------------+
target_compile_definitions(SDR_DEV_V2 PRIVATE
  DEBUG
  USE_PWR_LDO_SUPPLY
  USE_HAL_DRIVER
  STM32H723xx
)

target_include_directories(SDR_DEV_V2 PRIVATE
  Core/Inc
  Drivers/CMSIS_DSP/Include
  Drivers/CMSIS_DSP/PrivateInclude
  Drivers/STM32H7xx_HAL_Driver/Inc
  Drivers/STM32H7xx_HAL_Driver/Inc/Legacy
  Drivers/CMSIS/Device/ST/STM32H7xx/Include
  Drivers/CMSIS/Include
  TinyUSB
  TinyUSB/src
)

#--------------------------------------------------------------------+
# Link
#--------------------------------------------------------------------+
target_link_options(SDR_DEV_V2 PRIVATE
  ${MCU_FLAGS}
  -T${CMAKE_SOURCE_DIR}/STM32H723ZGTX_FLASH.ld
  -Wl,--gc-sections
  -Wl,-Map=${CMAKE_BINARY_DIR}/SDR_DEV_V2.map
  -Wl,--print-memory-usage
  -Wl,--no-warn-rwx-segments
  -specs=nano.specs
  -specs=nosys.specs
)

target_link_libraries(SDR_DEV_V2 PRIVATE m)

#--------------------------------------------------------------------+
# HEX / BIN / size
#--------------------------------------------------------------------+
add_custom_command(TARGET SDR_DEV_V2 POST_BUILD
  COMMAND ${CMAKE_OBJCOPY} -O ihex   $<TARGET_FILE:SDR_DEV_V2> ${CMAKE_BINARY_DIR}/SDR_DEV_V2.hex
  COMMAND ${CMAKE_OBJCOPY} -O binary $<TARGET_FILE:SDR_DEV_V2> ${CMAKE_BINARY_DIR}/SDR_DEV_V2.bin
  COMMAND ${CMAKE_SIZE} $<TARGET_FILE:SDR_DEV_V2>
  VERBATIM
)
