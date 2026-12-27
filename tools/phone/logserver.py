"""Serves this folder over http and stores whatever a page POSTs to /log?n=<name> as <name>.json in the folder given as argv[2]. argv[1] is the port."""
import http.server, os, sys, urllib.parse
out = sys.argv[2]
os.makedirs(out, exist_ok=True)
class H(http.server.SimpleHTTPRequestHandler):
    def do_POST(self):
        q = urllib.parse.parse_qs(urllib.parse.urlparse(self.path).query)
        name = os.path.basename(q.get('n', ['x'])[0]) or 'x'
        n = int(self.headers.get('Content-Length', '0'))
        open(os.path.join(out, name + '.json'), 'wb').write(self.rfile.read(n))
        self.send_response(204); self.end_headers()
    def log_message(self, *a): pass
http.server.ThreadingHTTPServer(('127.0.0.1', int(sys.argv[1])), H).serve_forever()
