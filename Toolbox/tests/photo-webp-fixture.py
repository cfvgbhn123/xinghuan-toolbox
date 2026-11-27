from PIL import Image
import io, base64
image = Image.new('RGB', (10, 8), (60, 160, 220))
stream = io.BytesIO()
image.save(stream, format='WEBP', lossless=False, quality=85)
print(base64.b64encode(stream.getvalue()).decode())
