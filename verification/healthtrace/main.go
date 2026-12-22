// Command healthtrace compares a single room visit against the server's DR_TRACE_HEALTH output.
// Client rows begin with the next simulation tick, RNG index, and fixed-point HP.
package main

import (
	"bufio"
	"errors"
	"fmt"
	"io"
	"os"
	"strconv"
	"strings"
)

type sample struct{ rng, hp uint32 }
type report struct {
	ConflictingClientTicks                                    int
	FirstConflict                                             uint32
	Compared, Missing, RNGDifferences, HPDifferences          int
	MissingClient                                             int
	FirstRNG, FirstHP, FirstMissingServer, FirstMissingClient uint32
	ServerHP, ClientHP                                        uint32
	MissingBoth                                               uint64
}

// Only the leading fields are required. Reject partial numbers such as "256.5".
func parseRow(line string, keys ...string) ([4]uint32, error) {
	var values [4]uint32
	for i, key := range keys {
		line = strings.TrimLeft(line, " \t")
		end := strings.IndexAny(line, " \t")
		if end < 0 {
			end = len(line)
		}
		field := line[:end]
		number, ok := strings.CutPrefix(field, key)
		value, err := strconv.ParseUint(number, 10, 32)
		if !ok || err != nil {
			return values, fmt.Errorf("invalid field %d: %.64q", i+1, field)
		}
		values[i] = uint32(value)
		line = line[end:]
	}
	return values, nil
}

func (r report) complete() bool {
	return r.ConflictingClientTicks == 0 && r.Compared > 0 && r.Missing == 0 && r.MissingClient == 0 && r.MissingBoth == 0 &&
		r.RNGDifferences == 0 && r.HPDifferences == 0
}

func compare(server, client io.Reader, entity uint32) (report, error) {
	var result report
	index := make(map[uint32]sample)
	logs := bufio.NewScanner(server)
	logs.Buffer(nil, 4<<20)
	for logs.Scan() {
		line := logs.Text()
		if !strings.HasPrefix(line, "[HEALTH-TICK] ") {
			continue
		}
		fields, err := parseRow(strings.TrimPrefix(line, "[HEALTH-TICK] "), "tick=", "entity=", "rng=", "hp=")
		if err != nil {
			return result, fmt.Errorf("server: %w", err)
		}
		tick, id, position, hp := fields[0], fields[1], fields[2], fields[3]
		if id != entity {
			continue
		}
		if tick == ^uint32(0) {
			return result, errors.New("server tick has no representable next client tick")
		}
		if _, found := index[tick]; found {
			return result, fmt.Errorf("duplicate server tick %d", tick)
		}
		index[tick] = sample{position % 624, hp}
	}
	if err := logs.Err(); err != nil {
		return result, err
	}
	rows := bufio.NewScanner(client)
	rows.Buffer(nil, 4<<20)
	var first, previous uint32
	var last, want sample
	var matched, conflict, rngDiff, hpDiff bool
	for rows.Scan() {
		if strings.TrimSpace(rows.Text()) == "" {
			continue
		}
		fields, err := parseRow(rows.Text(), "", "", "")
		if err != nil {
			return result, fmt.Errorf("client: %w", err)
		}
		tick, pos, hp := fields[0], fields[1], fields[2]
		current := sample{pos % 624, hp}
		if tick == 0 || tick < previous {
			return result, fmt.Errorf("invalid client tick %d", tick)
		}
		if tick == previous {
			if current == last {
				continue
			}
			if !conflict {
				if result.ConflictingClientTicks == 0 {
					result.FirstConflict = tick
				}
				result.ConflictingClientTicks++
				conflict = true
			}
		} else {
			if first == 0 {
				first = tick
			}
			previous = tick
			conflict, rngDiff, hpDiff = false, false, false
			// The client labels the completed state with the next tick to execute.
			want, matched = index[tick-1]
			if matched {
				delete(index, tick-1)
				result.Compared++
			} else {
				if result.Missing == 0 {
					result.FirstMissingServer = tick
				}
				result.Missing++
			}
		}
		last = current
		if !matched {
			continue
		}
		// Check every reading, but count each type of difference once per tick.
		if !rngDiff && want.rng != current.rng {
			rngDiff = true
			if result.RNGDifferences == 0 {
				result.FirstRNG = tick
			}
			result.RNGDifferences++
		}
		if !hpDiff && want.hp != hp {
			hpDiff = true
			if result.HPDifferences == 0 {
				result.FirstHP = tick
				result.ServerHP, result.ClientHP = want.hp, hp
			}
			result.HPDifferences++
		}
	}
	if err := rows.Err(); err != nil {
		return result, err
	}
	if result.Compared == 0 {
		return result, errors.New("no overlapping samples")
	}
	// Every unmatched server row is a gap in the client capture, including
	// missing prefixes and tails. Report all ticks on the client clock.
	result.MissingClient = len(index)
	for t := range index {
		tick := t + 1
		if result.FirstMissingClient == 0 || tick < result.FirstMissingClient {
			result.FirstMissingClient = tick
		}
		if tick < first {
			first = tick
		}
		if tick > previous {
			previous = tick
		}
	}
	result.MissingBoth = uint64(previous-first) + 1 - uint64(result.Compared) - uint64(result.Missing) - uint64(result.MissingClient)
	return result, nil
}

func run(args []string) error {
	if len(args) != 3 {
		return errors.New("usage: healthtrace SERVER_LOG CLIENT_LOG ENTITY_ID")
	}
	id, err := strconv.ParseUint(args[2], 10, 32)
	if err != nil || id == 0 {
		return errors.New("invalid entity ID")
	}
	server, err := os.Open(args[0])
	if err != nil {
		return err
	}
	defer server.Close()
	client, err := os.Open(args[1])
	if err != nil {
		return err
	}
	defer client.Close()
	r, err := compare(server, client, uint32(id))
	if err != nil {
		return err
	}
	fmt.Printf("%+v\n", r)
	if !r.complete() {
		return errors.New("incomplete or divergent trace")
	}
	return nil
}
func main() {
	if err := run(os.Args[1:]); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}
