FROM ubuntu:24.04
RUN apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y -qq systemd systemd-sysv dbus dbus-user-session polkitd curl ca-certificates python3 jq procps sudo openssl shellcheck >/dev/null \
 && useradd -m -s /bin/bash ada && echo 'ada ALL=(ALL) NOPASSWD:ALL' > /etc/sudoers.d/ada
CMD ["/sbin/init"]
