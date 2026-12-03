// Serves facedemo/face.html at /bard/desktop/face.html for release.yml's face host check. Logs the Authorization
// header it sees (only "present" or "missing"), to prove Bard adds the device key to /bard/* requests.
import http from "node:http"; import fs from "node:fs";
const page = fs.readFileSync(new URL("./face.html", import.meta.url));
http.createServer((req, res) => {
  fs.appendFileSync(new URL("./requests.log", import.meta.url), `${req.method} ${req.url} auth:${req.headers.authorization === "Bearer demo-key" ? "present" : "missing"}\n`);
  if (req.url.startsWith("/bard/desktop/face.html")) { res.writeHead(200, { "content-type": "text/html" }); res.end(page); }
  else { res.writeHead(404); res.end(); }
}).listen(8799, "127.0.0.1");
