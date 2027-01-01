#!/bin/sh
# Run only from the read-only lab CD on the private VirtualBox network.
set -eu
cd /mnt
ip link set lo up
ip link set eth0 up
ip address add 192.0.2.1/24 dev eth0
ip -6 address add 2001:db8:30::1/64 dev eth0
ip address add 198.51.100.42/32 dev lo
ip -6 address add 2001:db8:31::42/128 dev lo
ip route add default dev eth0
ip -6 route add default dev eth0
sleep 3
./singbox check -c peer.json
./singbox run -c peer.json >/tmp/box.log 2>&1 &
./peer > /tmp/peer.log 2>&1 &
sleep 1
cat /tmp/peer.log
head -10 /tmp/box.log
ip addr
