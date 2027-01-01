// A closed VirtualBox network. No routing, recursion, external DNS or Internet access.
// 192.0.2.1 / 2001:db8:30::1 are gateway addresses. The targets are on loopback.
package main

import (
	"bufio"
	"bytes"
	"encoding/binary"
	"fmt"
	"io"
	"log"
	"net"
	"strings"
	"time"
)

func must(err error) {
	if err != nil {
		log.Fatal(err)
	}
}

var reply4 = net.ParseIP("198.51.100.42").To4()
var reply6 = net.ParseIP("2001:db8:31::42").To16()

func answer(q []byte, from string) []byte {
	if len(q) < 17 || q[2]&0x80 != 0 || binary.BigEndian.Uint16(q[4:6]) != 1 {
		return nil
	}
	i := 12
	labels := []string{}
	for i < len(q) && q[i] != 0 {
		n := int(q[i])
		i++
		if n > 63 || i+n >= len(q) {
			return nil
		}
		labels = append(labels, string(q[i:i+n]))
		i += n
	}
	if i+5 > len(q) {
		return nil
	}
	name := strings.ToLower(strings.Join(labels, "."))
	if !strings.HasSuffix(name, ".tunnelito.test") {
		return nil
	}
	kind := binary.BigEndian.Uint16(q[i+1 : i+3])
	a := append([]byte(nil), q[:i+5]...)
	a[2], a[3] = 0x85, 0x80
	clear(a[6:12])
	var value []byte
	if kind == 1 {
		value = reply4
	}
	if kind == 28 {
		value = reply6
	}
	if len(value) > 0 {
		a[7] = 1
		a = append(a, 0xc0, 0x0c, 0, byte(kind), 0, 1, 0, 0, 0, 0, 0, byte(len(value)))
		a = append(a, value...)
	}
	log.Printf("dns from=%s query=%s type=%d", from, name, kind)
	return a
}
func serve(host, network string, port int) {
	endpoint := net.JoinHostPort(host, fmt.Sprint(port))
	payload := func(q []byte, from string) []byte {
		if port == 53 {
			return answer(q, from)
		}
		if !bytes.HasPrefix(q, []byte("tl-")) || len(q) > 128 {
			return nil
		}
		log.Printf("echo %s from=%s to=%s value=%q", network, from, endpoint, q)
		return q
	}
	if strings.HasPrefix(network, "udp") {
		conn, err := net.ListenPacket(network, endpoint)
		must(err)
		go func() {
			b := make([]byte, 1500)
			for {
				n, addr, err := conn.ReadFrom(b)
				must(err)
				if out := payload(b[:n], addr.String()); len(out) > 0 {
					conn.WriteTo(out, addr)
				}
			}
		}()
		return
	}
	l, err := net.Listen(network, endpoint)
	must(err)
	go func() {
		for {
			c, err := l.Accept()
			must(err)
			go func(c net.Conn) {
				defer c.Close()
				c.SetDeadline(time.Now().Add(4 * time.Second))
				var q []byte
				if port == 53 {
					var n uint16
					if binary.Read(c, binary.BigEndian, &n) != nil || n > 4096 {
						return
					}
					q = make([]byte, n)
					if _, err := io.ReadFull(c, q); err != nil {
						return
					}
				} else {
					q, err := bufio.NewReader(io.LimitReader(c, 129)).ReadBytes('\n')
					if err != nil {
						return
					}
					if out := payload(q, c.RemoteAddr().String()); len(out) > 0 {
						c.Write(out)
					}
					return
				}
				if out := payload(q, c.RemoteAddr().String()); len(out) > 0 {
					binary.Write(c, binary.BigEndian, uint16(len(out)))
					c.Write(out)
				}
			}(c)
		}
	}()
}
func main() {
	log.SetFlags(log.Ltime | log.Lmicroseconds | log.LUTC)
	for _, host := range []string{"198.51.100.42", "2001:db8:31::42", "192.0.2.1", "2001:db8:30::1"} {
		family := "4"
		if strings.Contains(host, ":") {
			family = "6"
		}
		for _, network := range []string{"tcp", "udp"} {
			serve(host, network+family, 53)
			serve(host, network+family, 18381)
		}
	}
	log.Print("READY")
	select {}
}
