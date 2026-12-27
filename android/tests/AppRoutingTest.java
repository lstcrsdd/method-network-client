package network.method.client;

import java.util.ArrayList;
import java.util.List;
import java.util.Set;

public final class AppRoutingTest {
    private static final List<String> operations = new ArrayList<>();
    private static final AppRouting.Builder builder = new AppRouting.Builder() {
        public boolean allow(String pkg) {
            if ("removed".equals(pkg)) return false;
            operations.add("allow " + pkg);
            return true;
        }

        public boolean exclude(String pkg) {
            operations.add("exclude " + pkg);
            return true;
        }
    };

    private static void check(boolean only, Set<String> packages, String... expected) throws Exception {
        operations.clear();
        new AppRouting(only, packages).apply("client", builder);
        if (!operations.equals(List.of(expected))) throw new AssertionError(operations);
    }

    public static void main(String[] args) throws Exception {
        check(true, Set.of("browser", "client", "removed"), "allow browser");
        check(false, Set.of("excluded", "client"), "exclude client", "exclude excluded");
        check(false, Set.of(), "exclude client");
        Set<String> choices = new java.util.HashSet<>(Set.of("browser"));
        AppRouting active = new AppRouting(true, choices);
        choices.clear();
        choices.add("other");
        operations.clear();
        active.apply("client", builder);
        if (!operations.equals(List.of("allow browser"))) throw new AssertionError(operations);
        for (Set<String> invalid : List.of(Set.<String>of(), Set.of("removed"), Set.of("client"))) {
            try {
                check(true, invalid);
                throw new AssertionError("Unexpected full tunnel");
            } catch (IllegalStateException expected) {
                if (!operations.isEmpty()) throw new AssertionError(operations);
            }
        }
        ApiSecret a = new ApiSecret(), b = new ApiSecret();
        if (!a.controller.startsWith("127.0.0.1:") || a.secret.length() != 64 || a.secret.equals(b.secret))
            throw new AssertionError("Invalid local session");
        System.out.println("OK split rules, empty selection, removed packages, loopback and per-session token");
    }
}
