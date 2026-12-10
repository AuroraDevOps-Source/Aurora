from pathlib import Path
from reportlab.pdfgen import canvas
from reportlab.lib.colors import HexColor
from pypdf import PdfReader

out=Path('D:/Development/Aurora/output/pdf');out.mkdir(parents=True,exist_ok=True)
path=out/'waylanders-article-sample.pdf'
c=canvas.Canvas(str(path),pagesize=(612,792))
c.setTitle('Article sample delivery ticket - conversion verification')
c.setFillColor(HexColor('#777777'));c.setFont('Helvetica-Bold',30);c.drawString(44,736,'ARTICLE.')
c.setFillColor(HexColor('#222222'));c.setFont('Helvetica',15);c.drawString(275,741,'Delivery Ticket')
c.setStrokeColor(HexColor('#BBBBBB'));c.line(44,716,568,716)
c.setFillColor(HexColor('#FFF2CE'));c.rect(44,671,524,28,fill=1,stroke=0)
c.setFillColor(HexColor('#604600'));c.setFont('Helvetica-Bold',11);c.drawString(56,681,'SAMPLE - TEST ONLY - DO NOT DISPATCH')
c.setFillColor(HexColor('#222222'));c.setFont('Helvetica-Bold',12);c.drawString(44,642,'Sample Conversion Recipient')
c.setFont('Helvetica',11)
for y,text in [(623,'100 Example Street'),(606,'Jacksonville, FL 32202'),(589,'United States'),(560,'Order #: SAMPLE-ARTICLE-20261204'),(541,'Carrier: Waylanders Delivery')]:c.drawString(44,y,text)
c.line(44,520,568,520)
c.setFont('Helvetica-Bold',10)
for x,text in [(44,'Box ID'),(130,'Description'),(356,'Dimensions (in)'),(464,'Weight (lb)'),(546,'Qty')]:c.drawString(x,495,text)
c.setFont('Helvetica',10)
for x,text in [(44,'SAMPLE01'),(130,'Sample side table - test item'),(356,'20 x 16 x 18'),(464,'25.5'),(546,'1')]:c.drawString(x,466,text)
c.line(44,446,568,446)
c.setFont('Helvetica-Bold',12);c.drawString(44,410,'Delivery Service')
c.setFont('Helvetica',11);c.drawString(44,390,'Ground-level Door')
c.setFont('Helvetica-Bold',12);c.drawString(44,351,'Delivery Instruction')
c.setFont('Helvetica',11);c.drawString(44,331,'Sample conversion verification only. Do not dispatch or deliver.')
c.setFillColor(HexColor('#777777'));c.setFont('Helvetica',9)
c.drawString(44,58,'Synthetic sample created for Waylanders document-conversion verification. No real shipment.')
c.save()
text=PdfReader(path).pages[0].extract_text()
assert all(s in text for s in ['ARTICLE.','SAMPLE-ARTICLE-20261204','Ground-level Door','25.5'])
print(path)
