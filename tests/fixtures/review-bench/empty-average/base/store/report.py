def summary(items):
    lines = [f"{name}: {price:.2f}" for name, price in items]
    return "\n".join(lines)
