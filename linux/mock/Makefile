CC ?= cc
CFLAGS ?= -O2 -std=c11 -Wall -Wextra -Wpedantic
LDLIBS = -lm

wheelgun-mock: wheelgun-mock.c
	$(CC) $(CFLAGS) -o $@ $< $(LDLIBS)

clean:
	rm -f wheelgun-mock

.PHONY: clean
