package network.method.client;

public final class PhysicalNetworkChoiceTest {
    private static void prefer(PhysicalNetworkChoice choice, String first, String second) {
        if (choice.priority(first) <= choice.priority(second)) throw new AssertionError(first + " <= " + second);
    }

    public static void main(String[] args) {
        var c = new PhysicalNetworkChoice();
        prefer(c, "wlan0", "rmnet0");
        for (String invalid : new String[]{null, "", "tun0", "lo"}) {
            c.add(invalid, false, true, true, true, true);
            if (c.priority(invalid) != -1) throw new AssertionError("non-physical interface");
        }
        c.add("wlan0", false, true, false, false, true);
        c.add("rmnet0", false, true, false, true, false);
        prefer(c, "rmnet0", "wlan0");
        c.add("vpn0", true, true, true, true, true);
        c.add("p2p0", false, false, true, true, true);
        prefer(c, "rmnet0", "vpn0");
        prefer(c, "rmnet0", "p2p0");
        c.add("wlan0", false, true, false, true, false);
        c.add("rmnet0", false, true, false, true, true);
        prefer(c, "rmnet0", "wlan0");
        c.add("wlan0", false, true, true, false, false);
        c.add("wlan0", false, true, false, false, false);
        prefer(c, "wlan0", "rmnet0");
        var next = new PhysicalNetworkChoice();
        next.add("eth0", false, true, true, true, false);
        prefer(next, "eth0", "wlan0");
        System.out.println("OK active physical network, VPN transport, unvalidated Wi-Fi, fallback and fresh snapshot");
    }
}
