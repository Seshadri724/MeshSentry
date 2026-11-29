cmake_minimum_required(VERSION 3.20)
project(meshsentry_core VERSION 1.2.0 LANGUAGES C CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

option(MESHSENTRY_ENABLE_SANITIZERS "Build native tests with ASan + UBSan" OFF)

# Static CRT (/MT) on Windows so Unity users never hit missing VCRedist DLL errors
if(MSVC)
    set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
endif()

# Universal binary support on macOS (arm64 + x86_64)
if(APPLE AND NOT CMAKE_OSX_ARCHITECTURES)
    set(CMAKE_OSX_ARCHITECTURES "arm64;x86_64")
endif()

set(TP_DIR "${CMAKE_CURRENT_SOURCE_DIR}/third_party")

# Build meshoptimizer as a static library
set(MESHOPT_BUILD_DEMO OFF CACHE BOOL "" FORCE)
set(MESHOPT_BUILD_GLTFPACK OFF CACHE BOOL "" FORCE)
set(MESHOPT_BUILD_SHARED_LIBS OFF CACHE BOOL "" FORCE)
add_subdirectory("${TP_DIR}/meshoptimizer" meshoptimizer_build)

set(MESHSENTRY_CORE_SOURCES
    src/meshsentry_core.cpp
    "${TP_DIR}/ufbx/ufbx.c"
)

add_library(meshsentry_core SHARED ${MESHSENTRY_CORE_SOURCES})
target_include_directories(meshsentry_core
    PUBLIC ${CMAKE_CURRENT_SOURCE_DIR}/include
    PRIVATE
        "${TP_DIR}/cgltf"
        "${TP_DIR}/ufbx"
        "${TP_DIR}/stb"
        "${TP_DIR}/v-hacd/include"
        "${TP_DIR}/meshoptimizer/src"
)
target_link_libraries(meshsentry_core PRIVATE meshoptimizer)
if(UNIX AND NOT APPLE)
    target_link_libraries(meshsentry_core PRIVATE pthread)
endif()

if(MSVC)
    target_compile_definitions(meshsentry_core PRIVATE _CRT_SECURE_NO_WARNINGS NOMINMAX)
    set_source_files_properties("${TP_DIR}/ufbx/ufbx.c" PROPERTIES COMPILE_OPTIONS "/W0")
else()
    set_source_files_properties("${TP_DIR}/ufbx/ufbx.c" PROPERTIES COMPILE_OPTIONS "-w")
endif()

enable_testing()
add_executable(meshsentry_native_tests tests/native_tests.cpp ${MESHSENTRY_CORE_SOURCES})
target_include_directories(meshsentry_native_tests
    PRIVATE
        ${CMAKE_CURRENT_SOURCE_DIR}/include
        "${TP_DIR}/cgltf"
        "${TP_DIR}/ufbx"
        "${TP_DIR}/stb"
        "${TP_DIR}/v-hacd/include"
        "${TP_DIR}/meshoptimizer/src"
)
target_link_libraries(meshsentry_native_tests PRIVATE meshoptimizer)
if(MSVC)
    target_compile_definitions(meshsentry_native_tests PRIVATE _CRT_SECURE_NO_WARNINGS NOMINMAX)
    set_source_files_properties("${TP_DIR}/ufbx/ufbx.c" PROPERTIES COMPILE_OPTIONS "/W0")
else()
    target_link_libraries(meshsentry_native_tests PRIVATE pthread)
    set_source_files_properties("${TP_DIR}/ufbx/ufbx.c" PROPERTIES COMPILE_OPTIONS "-w")
endif()

if(MESHSENTRY_ENABLE_SANITIZERS AND NOT MSVC)
    target_compile_options(meshsentry_native_tests PRIVATE -fsanitize=address,undefined -fno-omit-frame-pointer -g)
    target_link_options(meshsentry_native_tests PRIVATE -fsanitize=address,undefined)
endif()

add_test(NAME meshsentry_native_tests COMMAND meshsentry_native_tests)
