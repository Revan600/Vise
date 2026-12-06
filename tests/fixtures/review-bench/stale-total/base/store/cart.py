class Cart:
    def __init__(self):
        self.items = []
        self.total = 0.0

    def add(self, name, price):
        self.items.append((name, price))
        self.total += price
