CXX ?= g++
CXXFLAGS ?= -std=c++17 -O2 -Wall -Wextra
LDFLAGS ?= -static -static-libgcc -static-libstdc++
LDLIBS = -lwinhttp -lshell32 -lws2_32 -lbcrypt -ld2d1 -ldwrite -lcrypt32
WINDRES ?= windres

# Lensing is 64-bit Windows only (win64).
ifneq ($(findstring x86_64,$(shell $(CXX) -dumpmachine 2>/dev/null)),x86_64)
$(error Lensing targets 64-bit Windows only: use x86_64-w64-mingw32-g++)
endif

VERSION := $(strip $(shell cat VERSION))
CXXFLAGS += -DTG_VERSION=\"$(VERSION)\" -DUNICODE -D_UNICODE -MMD -MP

COMMON_SRCS = src/downloader.cpp src/http_client.cpp src/api_server.cpp src/filename.cpp \
              src/hls.cpp src/dash.cpp src/segdl.cpp src/mux.cpp src/native_host.cpp src/d2d_util.cpp \
              src/sha256.cpp src/update.cpp src/resolver.cpp src/progress.cpp src/util.cpp src/grab.cpp \
              src/i18n.cpp src/postprocess.cpp src/socks_bridge.cpp src/secret.cpp
COMMON_OBJS = $(COMMON_SRCS:.cpp=.o)
DEPS = $(COMMON_OBJS:.o=.d) src/main.d src/gui.d
RES = src/lensing.res

all: lensing.exe lensing-gui.exe

lensing.exe: src/main.o $(COMMON_OBJS) $(RES)
	$(CXX) $(CXXFLAGS) $(LDFLAGS) -o $@ src/main.o $(COMMON_OBJS) $(RES) $(LDLIBS)

lensing-gui.exe: src/gui.o $(COMMON_OBJS) $(RES)
	$(CXX) $(CXXFLAGS) $(LDFLAGS) -mwindows -o $@ src/gui.o $(COMMON_OBJS) $(RES) \
		$(LDLIBS) -lcomctl32 -lgdi32 -lole32 -luuid

$(RES): src/lensing.rc src/app.ico src/lensing.manifest
	$(WINDRES) -I src -i src/lensing.rc -O coff -o $@

# VERSION is baked into every object (-DTG_VERSION), so a version bump must
# rebuild them even when no source file changed.
%.o: %.cpp VERSION
	$(CXX) $(CXXFLAGS) -pthread -c $< -o $@

clean:
	rm -f $(COMMON_OBJS) src/main.o src/gui.o $(RES) lensing.exe lensing-gui.exe $(DEPS)

-include $(DEPS)

.PHONY: all clean
