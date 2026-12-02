# Toolchain: GNU Arm Embedded GCC for STM32H723
#
# Usage:
#   cmake -S . -B build -G Ninja ^
#         -DCMAKE_TOOLCHAIN_FILE=cmake/arm-none-eabi.cmake ^
#         -DCMAKE_BUILD_TYPE=Release
#
# Optional:
#   -DTOOLCHAIN_DIR=C:/path/to/arm-none-eabi/bin
# or environment variable ARM_TOOLCHAIN_DIR.

set(CMAKE_SYSTEM_NAME Generic)
set(CMAKE_SYSTEM_PROCESSOR arm)
set(CMAKE_TRY_COMPILE_TARGET_TYPE STATIC_LIBRARY)

if(WIN32)
  set(_EXE ".exe")
else()
  set(_EXE "")
endif()

# 1) Explicit -DTOOLCHAIN_DIR
# 2) Environment ARM_TOOLCHAIN_DIR
# 3) arm-none-eabi-gcc in PATH
# 4) Known local installations
if(NOT TOOLCHAIN_DIR AND DEFINED ENV{ARM_TOOLCHAIN_DIR})
  set(TOOLCHAIN_DIR "$ENV{ARM_TOOLCHAIN_DIR}")
endif()

if(NOT TOOLCHAIN_DIR)
  find_program(_ARM_GCC arm-none-eabi-gcc)
  if(_ARM_GCC)
    get_filename_component(TOOLCHAIN_DIR "${_ARM_GCC}" DIRECTORY)
  endif()
endif()

if(NOT TOOLCHAIN_DIR)
  file(GLOB _ARM_GCC_CANDIDATES
    "C:/Users/Ingener/tools/xpack-arm-none-eabi-gcc-*/bin"
    "C:/Users/Ingener/.platformio/packages/toolchain-gccarmnoneeabi/bin"
    "C:/Program Files (x86)/GNU Arm Embedded Toolchain/*/bin"
    "C:/Program Files/GNU Arm Embedded Toolchain/*/bin"
    "/opt/arm-none-eabi/bin"
    "/usr/bin"
  )
  if(_ARM_GCC_CANDIDATES)
    list(SORT _ARM_GCC_CANDIDATES)
    list(GET _ARM_GCC_CANDIDATES -1 TOOLCHAIN_DIR)
  endif()
endif()

if(NOT TOOLCHAIN_DIR)
  message(FATAL_ERROR
    "arm-none-eabi-gcc not found. Install GNU Arm Embedded Toolchain "
    "or pass -DTOOLCHAIN_DIR=<path to bin>.")
endif()

message(STATUS "ARM toolchain: ${TOOLCHAIN_DIR}")

set(CMAKE_C_COMPILER   "${TOOLCHAIN_DIR}/arm-none-eabi-gcc${_EXE}")
set(CMAKE_ASM_COMPILER "${TOOLCHAIN_DIR}/arm-none-eabi-gcc${_EXE}")
set(CMAKE_AR           "${TOOLCHAIN_DIR}/arm-none-eabi-ar${_EXE}")
set(CMAKE_RANLIB       "${TOOLCHAIN_DIR}/arm-none-eabi-ranlib${_EXE}")
set(CMAKE_OBJCOPY      "${TOOLCHAIN_DIR}/arm-none-eabi-objcopy${_EXE}")
set(CMAKE_OBJDUMP      "${TOOLCHAIN_DIR}/arm-none-eabi-objdump${_EXE}")
set(CMAKE_SIZE         "${TOOLCHAIN_DIR}/arm-none-eabi-size${_EXE}")

set(CMAKE_FIND_ROOT_PATH_MODE_PROGRAM NEVER)
set(CMAKE_FIND_ROOT_PATH_MODE_LIBRARY ONLY)
set(CMAKE_FIND_ROOT_PATH_MODE_INCLUDE ONLY)
set(CMAKE_FIND_ROOT_PATH_MODE_PACKAGE ONLY)
