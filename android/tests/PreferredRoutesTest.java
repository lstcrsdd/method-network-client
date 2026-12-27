package network.method.client;
import java.util.*;
import org.json.*;
public final class PreferredRoutesTest {
 static void require(boolean ok) { if (!ok) throw new AssertionError(); }
 public static void main(String[] args) throws Exception {
   var r = new PreferredRoutes();
   var config = new JSONArray("[{tag:R0,server:a},{tag:R1,server:a},{tag:R2,server:b},{tag:AX.one,type:urltest,outbounds:[R0,R1]},{tag:AX.two,type:urltest,outbounds:[R2]},{tag:L.web,type:selector,outbounds:[AX.one,AX.two,block]},{tag:L.x,type:selector,outbounds:[AX.two,block]},{tag:L.ru,type:selector,outbounds:[direct]}]");
   r.configure(config,true);
   require(config.getJSONObject(5).getString("default").equals("R0"));
   require(config.getJSONObject(3).getJSONArray("outbounds").length()==1);
   require(!config.getJSONObject(6).has("default") && !config.getJSONObject(7).has("default"));
   var state = new JSONObject("{L.web:{now:R0,all:[AX.one,AX.two,block,R0]},L.ru:{now:direct,all:[direct]},AX.one:{now:R1},AX.two:{now:R2}}");
   var lanes = Arrays.asList("L.web","L.ru");
   var samples = new HashMap<>(Map.of("AX.one",12,"AX.two",120,"R0",-1));
   var moves = new ArrayList<String>();
   PreferredRoutes.Select select=(lane,route)->moves.add(lane+"->"+route);
   r.reconcile(state,lanes,samples,select);
   require(moves.isEmpty());
   samples.put("R0",200);r.reconcile(state,lanes,samples,select);
   samples.put("R0",-1);r.reconcile(state,lanes,samples,select);
   require(moves.isEmpty());
   r.reconcile(state,lanes,samples,select);
   require(moves.equals(List.of("L.web->AX.two")));
   moves.clear();samples.put("AX.one",-1);samples.put("AX.two",-1);
   r.reconcile(state,lanes,samples,select);require(moves.isEmpty());
   System.out.println("OK protected selection / two misses / alternate host / direct route unchanged / no viable fallback");
 }
}
