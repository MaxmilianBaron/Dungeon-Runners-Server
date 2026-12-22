package main

import (
	"strings"
	"testing"
)

func TestCompare(t *testing.T) {
	server := "boot\n[HEALTH-TICK] tick=30 entity=8 rng=18 hp=0\n[HEALTH-TICK] tick=30 entity=9 rng=625 hp=256\n[HEALTH-TICK] tick=31 entity=9 rng=627 hp=0\n"
	for _, tc := range []struct {
		client string
		want   report
		fail   bool
	}{
		{"31 1 256 50 70\n32 3 0", report{Compared: 2}, false},
		{"31 2 256\n32 3 1\n34 4 0", report{Compared: 2, Missing: 1, RNGDifferences: 1, HPDifferences: 1, FirstRNG: 31, FirstHP: 32, ClientHP: 1, FirstMissingServer: 34, MissingBoth: 1}, false},
		{"30 1 256", report{}, true},
		{"31 1 256\n31 1 256", report{Compared: 1, MissingClient: 1, FirstMissingClient: 32}, false},
		{"31 1 256\n31 1 255\n31 1 254\n31 1 256\n32 3 1", report{Compared: 2, ConflictingClientTicks: 1, FirstConflict: 31, HPDifferences: 2, FirstHP: 31, ServerHP: 256, ClientHP: 255}, false},
		{"31 -1 256", report{}, true},
	} {
		got, err := compare(strings.NewReader(server), strings.NewReader(tc.client), 9)
		if (err != nil) != tc.fail || (!tc.fail && got != tc.want) {
			t.Errorf("%q got %+v err=%v", tc.client, got, err)
		}
	}
}

func TestCoverage(t *testing.T) {
	const start = "[HEALTH-TICK] tick=0 entity=9 rng=1 hp=256\n"
	const hit = "[HEALTH-TICK] tick=1 entity=9 rng=2 hp=0\n"
	const heal = "[HEALTH-TICK] tick=2 entity=9 rng=3 hp=256\n"
	const sparse = "1 1 256\n3 3 256"
	for _, tc := range []struct {
		name, server, client string
		want                 report
		clean                bool
	}{
		{"missed death", start + hit + heal, sparse, report{Compared: 2, MissingClient: 1, FirstMissingClient: 2}, false},
		{"both skip", start + heal, sparse, report{Compared: 2, MissingBoth: 1}, false},
		{"prefix and tail", start + hit + heal, "2 2 0", report{Compared: 1, MissingClient: 2, FirstMissingClient: 1}, false},
		{"single wire unit", start, "1 1 255", report{Compared: 1, HPDifferences: 1, FirstHP: 1, ServerHP: 256, ClientHP: 255}, false},
		{"duplicate", start + hit, "1 1 256\n1 1 256\n2 2 0", report{Compared: 2}, true},
	} {
		got, err := compare(strings.NewReader(tc.server), strings.NewReader(tc.client), 9)
		if err != nil || got != tc.want || got.complete() != tc.clean {
			t.Errorf("%s: %+v %v", tc.name, got, err)
		}
	}
}

func TestInvalidTrace(t *testing.T) {
	const row = "[HEALTH-TICK] tick=0 entity=9 rng=1 hp=256"
	for _, tc := range [][2]string{
		{row, "1 1 256.5"}, {row + "x", "1 1 256"}, {row + "\n" + row, "1 1 256"},
		{strings.Replace(row, "tick=0", "tick=4294967295", 1), "1 1 256"},
	} {
		if _, err := compare(strings.NewReader(tc[0]), strings.NewReader(tc[1]), 9); err == nil {
			t.Errorf("accepted %q", tc)
		}
	}
}
