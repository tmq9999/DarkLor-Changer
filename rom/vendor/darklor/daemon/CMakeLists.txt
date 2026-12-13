cmake_minimum_required(VERSION 3.22)
project(darklord_host LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

add_library(darklor_core STATIC
    src/atomic_io.cpp
    src/auth_hmac.cpp
    src/backup_stream.cpp
    src/early_init.cpp
    src/process_exec.cpp
    src/profile_kv.cpp
    src/rpc_protocol.cpp
    src/sha256.cpp
    src/tproxy_manager.cpp
    src/usb_net_ctl.cpp
    src/widevine_id.cpp
    src/wipe_engine.cpp
)
target_include_directories(darklor_core PUBLIC include)
target_compile_options(darklor_core PRIVATE -Wall -Wextra -Werror)

enable_testing()

function(add_darklor_test name source)
    add_executable(${name} ${source})
    target_link_libraries(${name} PRIVATE darklor_core)
    target_compile_options(${name} PRIVATE -Wall -Wextra -Werror)
    add_test(NAME ${name} COMMAND ${name})
endfunction()

add_darklor_test(test_profile_kv tests/test_profile_kv.cpp)
add_darklor_test(test_rpc_auth tests/test_rpc_auth.cpp)
add_darklor_test(test_wipe_and_tproxy tests/test_wipe_and_tproxy.cpp)
target_compile_definitions(test_wipe_and_tproxy PRIVATE DARKLOR_DAEMON_SRC_DIR="${CMAKE_CURRENT_SOURCE_DIR}")
add_darklor_test(test_widevine_hmac tests/test_widevine_hmac.cpp)
add_darklor_test(test_daemon_ops tests/test_daemon_ops.cpp)
target_compile_definitions(test_daemon_ops PRIVATE DARKLOR_DAEMON_SRC_DIR="${CMAKE_CURRENT_SOURCE_DIR}")
add_darklor_test(test_usb_net tests/test_usb_net.cpp)

find_package(Threads REQUIRED)
add_executable(darklord src/main.cpp)
target_link_libraries(darklord PRIVATE darklor_core Threads::Threads)
target_compile_options(darklord PRIVATE -Wall -Wextra -Werror)
