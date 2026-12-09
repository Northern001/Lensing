CXX ?= g++
CXXFLAGS ?= -std=c++17 -O2 -Wall -Wextra
LDFLAGS ?= -static -static-libgcc -static-libstdc++
LDLIBS = -lwinhttp -lshell32 -lws2_32

# Single source of truth for the version string.
VERSION := $(strip $(shell cat VERSION))
CXXFLAGS += -DTG_VERSION=\"$(VERSION)\"

SRCS = src/main.cpp src/downloader.cpp src/http_client.cpp src/api_server.cpp src/filename.cpp \
       src/sha256.cpp src/progress.cpp src/util.cpp
OBJS = $(SRCS:.cpp=.o)

all: turboget.exe

turboget.exe: $(OBJS)
	$(CXX) $(CXXFLAGS) $(LDFLAGS) -o $@ $(OBJS) $(LDLIBS)

%.o: %.cpp
	$(CXX) $(CXXFLAGS) -pthread -c $< -o $@

clean:
	rm -f $(OBJS) turboget.exe

.PHONY: all clean
