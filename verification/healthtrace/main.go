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
	Compared, Missing, RNGDifferences, HPDifferences int
	FirstRNG, FirstHP                                uint32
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
		var tick, id, position, hp uint32
		if _, err := fmt.Sscanf(line, "[HEALTH-TICK] tick=%d entity=%d rng=%d hp=%d", &tick, &id, &position, &hp); err != nil {
			return result, err
		}
		if id != entity {
			continue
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
	var previous uint32
	var last sample
	for rows.Scan() {
		if strings.TrimSpace(rows.Text()) == "" {
			continue
		}
		var tick, pos, hp uint32
		if _, err := fmt.Sscanf(rows.Text(), "%d %d %d", &tick, &pos, &hp); err != nil {
			return result, err
		}
		current := sample{pos % 624, hp}
		if tick != 0 && tick == previous && current == last {
			continue
		}
		if tick == 0 || tick <= previous {
			return result, fmt.Errorf("invalid client tick %d", tick)
		}
		previous = tick
		last = current
		// The client labels the completed state with the next tick to execute.
		want, ok := index[tick-1]
		if !ok {
			result.Missing++
			continue
		}
		result.Compared++
		if want.rng != pos%624 {
			if result.RNGDifferences == 0 {
				result.FirstRNG = tick
			}
			result.RNGDifferences++
		}
		if want.hp != hp {
			if result.HPDifferences == 0 {
				result.FirstHP = tick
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
	if r.Missing+r.RNGDifferences+r.HPDifferences != 0 {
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
