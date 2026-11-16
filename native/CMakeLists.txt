cmake_minimum_required(VERSION 3.24)

# Static CRT: the DLL is loaded into EFT and must not depend on a Visual C++ redistributable.
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

project(FuckThisJITNative LANGUAGES CXX)

add_library(FuckThisJITNative SHARED src/ftj.cpp)
target_compile_features(FuckThisJITNative PRIVATE cxx_std_20)
target_include_directories(FuckThisJITNative PRIVATE include)
target_compile_definitions(FuckThisJITNative PRIVATE FTJ_EXPORTS WIN32_LEAN_AND_MEAN NOMINMAX)
target_compile_options(FuckThisJITNative PRIVATE /W4 /WX /permissive- /EHsc /Zc:__cplusplus)
target_link_options(FuckThisJITNative PRIVATE /WX)
set_target_properties(FuckThisJITNative PROPERTIES
    OUTPUT_NAME "FuckThisJIT.Native"
    PREFIX "")
