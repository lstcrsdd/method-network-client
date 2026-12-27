package network.method.client;

import java.net.InetAddress;
import java.net.ServerSocket;
import java.security.SecureRandom;

/** Одна пара адреса и секрета для одного запуска туннеля. */
final class ApiSecret {
    private static final SecureRandom RANDOM = new SecureRandom();
    final String controller;
    final String secret = randomToken();

    ApiSecret() throws java.io.IOException {
        try (ServerSocket socket = new ServerSocket(0, 1, InetAddress.getByName("127.0.0.1"))) {
            controller = "127.0.0.1:" + socket.getLocalPort();
        }
    }

    static String randomToken() {
        byte[] bytes = new byte[32];
        RANDOM.nextBytes(bytes);
        StringBuilder text = new StringBuilder(64);
        for (byte b : bytes) text.append(String.format(java.util.Locale.ROOT, "%02x", b));
        return text.toString();
    }
}
