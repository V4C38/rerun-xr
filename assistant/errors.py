"""Shared service errors, including when the broker runs as a module CLI."""


class BrokerError(Exception):
    def __init__(self, code, status=400):
        super().__init__(code)
        self.code, self.status = code, status
