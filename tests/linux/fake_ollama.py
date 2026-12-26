#!/usr/bin/env python3
"""Answers like Ollama on the port given, and downloads nothing. The tests never use a real Ollama."""
import json, sys, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

models = []

class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args): pass

    def reply(self, *lines, pause=0):
        self.send_response(200)
        self.send_header('Content-Type', 'application/json')
        self.end_headers()
        for line in lines:
            self.wfile.write((json.dumps(line) + '\n').encode())
            self.wfile.flush()
            time.sleep(pause)

    def do_GET(self):
        if self.path == '/api/version': self.reply({'version': '0.40.0'})
        else: self.reply({'models': [{'name': m, 'digest': 'sha256:ab', 'size': 1} for m in models]})

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        if self.path == '/api/pull':
            part = lambda done: {'status': 'pulling', 'digest': 'a', 'total': 100, 'completed': done}
            self.reply(*[part(n) for n in range(10, 100, 10)], pause=0.3)
            models.append(body['model'])
            self.wfile.write(b'{"status":"success"}\n')
        elif self.path == '/api/show': self.reply({'capabilities': ['completion', 'vision']})
        elif self.path == '/api/chat': self.reply({'message': {'role': 'assistant', 'content': 'A test picture.'}, 'done': True})

ThreadingHTTPServer(('127.0.0.1', int(sys.argv[1])), Handler).serve_forever()
