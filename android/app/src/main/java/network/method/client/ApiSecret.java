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

    void validate(org.json.JSONObject config) throws org.json.JSONException {
        org.json.JSONArray inputs = config.getJSONArray("inbounds");
        org.json.JSONObject api = config.getJSONObject("experimental").getJSONObject("clash_api");
        if (inputs.length() != 1 || !"tun".equals(inputs.getJSONObject(0).getString("type"))
                || !controller.equals(api.getString("external_controller"))
                || !secret.equals(api.getString("secret"))) {
            throw new IllegalStateException("неверная конфигурация локального API");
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
