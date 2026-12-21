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
		{"31 2 256\n32 3 1\n34 4 0", report{Compared: 2, Missing: 1, RNGDifferences: 1, HPDifferences: 1, FirstRNG: 31, FirstHP: 32}, false},
		{"30 1 256", report{}, true},
		{"31 1 256\n31 1 256", report{Compared: 1}, false},
		{"31 1 256\n31 1 255", report{}, true},
		{"31 -1 256", report{}, true},
	} {
		got, err := compare(strings.NewReader(server), strings.NewReader(tc.client), 9)
		if (err != nil) != tc.fail || (!tc.fail && got != tc.want) {
			t.Errorf("%q got %+v err=%v", tc.client, got, err)
		}
	}
}
