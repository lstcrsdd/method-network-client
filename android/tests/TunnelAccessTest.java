package network.method.client;

import java.util.HashSet;
import java.util.Set;
import org.json.JSONArray;
import org.json.JSONObject;

public final class TunnelAccessTest {
    private static void require(boolean value) {
        if (!value) throw new AssertionError();
    }

    private static void mustReject(ApiSecret session, JSONObject config) throws Exception {
        try {
            session.validate(config);
            throw new AssertionError("Invalid VPN configuration accepted");
        } catch (IllegalStateException expected) {
            // Валидный JSON, но конфигурация не соответствует сеансу.
        }
    }

    private static void checkLocalApi(JSONObject config) throws Exception {
        ApiSecret session = new ApiSecret();
        JSONObject api = new JSONObject().put("external_controller", session.controller)
                .put("secret", session.secret);
        config.put("experimental", new JSONObject().put("clash_api", api));
        session.validate(config);
        mustReject(new ApiSecret(), config);
        api.put("secret", "");
        mustReject(session, config);
        api.put("secret", session.secret).put("external_controller", "0.0.0.0:9090");
        mustReject(session, config);
        api.put("external_controller", session.controller);
        config.getJSONArray("inbounds").put(new JSONObject().put("type", "mixed"));
        mustReject(session, config);
    }

    public static void main(String[] args) throws Exception {
        Set<Integer> selected = new HashSet<>(Set.of(10109));
        TunnelAccess only = new TunnelAccess(true, selected);
        TunnelAccess except = new TunnelAccess(false, selected);
        selected.clear();
        require(only.allows(10109) && !only.allows(10110));
        require(!except.allows(10109) && except.allows(10110));
        require(!only.allows(-1) && !except.allows(-1));
        require(!new AppRouting(false, Set.of()).split());
        require(new AppRouting(true, Set.of("browser")).split());
        require(new AppRouting(false, Set.of("outside")).split());

        JSONObject config = new JSONObject("{inbounds:[{type:tun,tag:input}],"
                + "route:{rules:[{action:sniff},{action:hijack-dns},{outbound:direct}],final:web}}");
        JSONObject route = config.getJSONObject("route");
        JSONArray original = route.getJSONArray("rules");
        TunnelAccess.protect(config);
        JSONArray rules = route.getJSONArray("rules");
        require(rules.length() == original.length() + 1);
        JSONObject guard = rules.getJSONObject(0);
        require("logical".equals(guard.getString("type")) && "and".equals(guard.getString("mode")));
        require("reject".equals(guard.getString("action")));
        JSONArray terms = guard.getJSONArray("rules");
        require(terms.length() == 2 && "input".equals(terms.getJSONObject(0).getString("inbound")));
        require(terms.getJSONObject(1).getBoolean("invert"));
        require(TunnelAccess.APPROVED.equals(terms.getJSONObject(1).getString("user")));
        for (int i = 0; i < original.length(); i++) require(rules.get(i + 1) == original.get(i));
        require("web".equals(route.getString("final")));
        checkLocalApi(config);
        System.out.println("OK split ownership, unknown owner, TUN guard before DNS, session API and single inbound");
    }
}
